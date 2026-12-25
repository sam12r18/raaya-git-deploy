using System.Text;
using RaayaGitDeploy.Core.Git;

namespace RaayaGitDeploy.Infrastructure.GitCli;

public sealed record GitMergePlan(string Path,string Branch,string Head,string Upstream,string UpstreamHead,string Status);
public sealed record GitMergeConflict(string Path,string? Ours,string? OursMode,string? Theirs,string? TheirsMode)
{
    public override string ToString()=>Path;
}
public sealed record GitConflictSide(string Text,string? Sha,bool IsAvailable);
public sealed record GitMergeOutcome(string Message,string? BackupSha,IReadOnlyList<GitMergeConflict> Conflicts);

/// <summary>Explicit desktop merge only. No reset, stash deletion, push, upload or conflict resolution.</summary>
public sealed class GitMergeService(IGitProcessRunner runner)
{
    private Task<GitCommandResult> Run(string path,string[] args,CancellationToken ct)=>runner.RunAsync(path,args,ct);
    private async Task<string> Output(string path,string[] args,CancellationToken ct)
    {
        var result=await Run(path,args,ct);
        if(result.ExitCode!=0) throw new InvalidOperationException($"Git {args[0]} failed: {Detail(result)}");
        return result.StandardOutput;
    }
    private static string Detail(GitCommandResult result)
    {
        var value=(string.IsNullOrWhiteSpace(result.StandardError)?result.StandardOutput:result.StandardError).Trim();
        return value.Length>1000?value[..1000]+"…":value;
    }
    private static bool Sha(string? value)=>value is not null&&(value.Length is 40 or 64)&&value.All(Uri.IsHexDigit);
    private async Task<string> Ref(string path,string reference,CancellationToken ct)
    {
        var value=(await Output(path,["rev-parse","--verify",reference],ct)).Trim();
        if(!Sha(value))throw new InvalidOperationException("Git did not return an exact commit.");
        return value;
    }
    private async Task<string?> StashRef(string path,CancellationToken ct)
    {
        var result=await Run(path,["rev-parse","--verify","refs/stash"],ct);
        return result.ExitCode==0&&Sha(result.StandardOutput.Trim())?result.StandardOutput.Trim():null;
    }

    private async Task GuardOperation(string path,CancellationToken ct)
    {
        foreach(var name in new[]{"MERGE_HEAD","CHERRY_PICK_HEAD","REVERT_HEAD","rebase-merge","rebase-apply","sequencer","BISECT_LOG"})
        {
            var location=(await Output(path,["rev-parse","--git-path",name],ct)).TrimEnd('\r','\n');
            var full=Path.GetFullPath(location,path);
            if(File.Exists(full)||Directory.Exists(full))throw new InvalidOperationException("Finish the existing Git operation before starting another merge. Existing conflicts can be reviewed separately.");
        }
        if((await ReadConflictsAsync(path,ct)).Count>0)throw new InvalidOperationException("Resolve the existing conflicts first.");
    }

    public async Task<GitMergePlan> PrepareAsync(string path,CancellationToken ct)
    {
        await GuardOperation(path,ct);
        return await Snapshot(path,ct);
    }
    private async Task<GitMergePlan> Snapshot(string path,CancellationToken ct)
    {
        var branch=(await Output(path,["branch","--show-current"],ct)).Trim();
        if(branch.Length==0)throw new InvalidOperationException("Check out a branch before merging.");
        var upstream=(await Output(path,["rev-parse","--symbolic-full-name","@{u}"],ct)).Trim();
        if(!upstream.StartsWith("refs/",StringComparison.Ordinal))throw new InvalidOperationException("No valid upstream is configured.");
        return new(path,branch,await Ref(path,"HEAD",ct),upstream,await Ref(path,"@{u}",ct),
            await Output(path,["status","--porcelain=v2","-z","--untracked-files=all"],ct));
    }

    public async Task<GitMergeOutcome> MergeAsync(GitMergePlan plan,CancellationToken ct)
    {
        var path=plan.Path;
        await GuardOperation(path,ct);
        if(await Snapshot(path,ct)!=plan)throw new InvalidOperationException("Branch, upstream or local change status changed. Review again.");
        // Fetch without touching the working tree; verify the checkout and dirty status again.
        await Output(path,["fetch"],ct);
        var fetched=await Snapshot(path,ct);
        if(fetched.Branch!=plan.Branch||fetched.Head!=plan.Head||fetched.Upstream!=plan.Upstream||fetched.Status!=plan.Status)
            throw new InvalidOperationException("The repository changed during fetch. Review again.");
        await GuardOperation(path,ct);
        var upstream=fetched.UpstreamHead;
        if((await Run(path,["merge-base","--is-ancestor",upstream,fetched.Head],ct)).ExitCode==0)
            return new("Already contains the fetched upstream. Local edits were not touched.",null,[]);
        await Output(path,["merge-base",fetched.Head,upstream],ct); // reject unrelated histories before stash
        string? backup=null;
        try
        {
            if(fetched.Status.Length>0)
            {
                var previous=await StashRef(path,ct);
                var marker="Raaya Git Deploy: retained pre-merge backup "+Guid.NewGuid().ToString("N");
                var stashResult=await Run(path,["stash","push","--include-untracked","-m",marker],ct);
                backup=await StashRef(path,ct);
                if(stashResult.ExitCode!=0||backup is null||backup==previous)
                    return new("Merge did not start. Stash was not confirmed; inspect local files and stash list. "+Detail(stashResult),backup!=previous?backup:null,[]);
                var subject=await Output(path,["show","-s","--format=%s",backup],ct);
                if(!subject.TrimEnd().EndsWith(marker,StringComparison.Ordinal)||await Ref(path,backup+"^1",ct)!=fetched.Head)
                    return new("Merge did not start: the new stash identity could not be verified. Inspect the retained stash list.",backup,[]);
                var after=await Snapshot(path,ct);
                if(after.Status.Length!=0||after.Head!=fetched.Head||after.Branch!=fetched.Branch||after.Upstream!=fetched.Upstream||after.UpstreamHead!=upstream)
                    return new("Merge did not start: the checkout changed or is still dirty. Local backup is retained; inspect it before proceeding.",backup,[]);
            }
            await GuardOperation(path,ct);
            // Pin the fetched SHA. Disable rerere and automatic stash behavior, and refuse ignored-file collisions.
            var result=await Run(path,["-c","rerere.enabled=false","-c","rerere.autoupdate=false","merge","--ff","--no-edit","--no-autostash","--no-overwrite-ignore",upstream],ct);
            var conflicts=await ReadConflictsAsync(path,ct);
            if(result.ExitCode!=0||conflicts.Count>0)
                return new("Merge stopped. No local backup was reapplied. Review conflicts or the Git error. "+Detail(result),backup,conflicts);
            if(backup is null)return new("Merge completed. No files were pushed or uploaded.",null,[]);
            var status=await Snapshot(path,ct);
            if(status.Branch!=fetched.Branch||status.Status.Length!=0||(await Run(path,["merge-base","--is-ancestor",upstream,status.Head],ct)).ExitCode!=0)
                return new("Merge completed, but the checkout changed. Backup remains unapplied.",backup,[]);
            // Restore staged/unstaged distinctions when Git can; never pop or retry with weaker options.
            var apply=await Run(path,["-c","rerere.enabled=false","-c","rerere.autoupdate=false","stash","apply","--index",backup],ct);
            conflicts=await ReadConflictsAsync(path,ct);
            return new(apply.ExitCode==0&&conflicts.Count==0
                ?"Merge completed and local edits restored. Backup retained."
                :"Merge completed, but restoring local edits stopped. Backup retained; review conflicts or Git error before trying again. "+Detail(apply),
                backup,conflicts);
        }
        catch(Exception ex)
        {
            return new("Operation interrupted. Inspect repository and stash list before continuing. "+ex.Message,backup,[]);
        }
    }

    public async Task<IReadOnlyList<GitMergeConflict>> ReadConflictsAsync(string path,CancellationToken ct)
    {
        var text=await Output(path,["ls-files","--unmerged","-z"],ct);
        var entries=new Dictionary<string,(string? ours,string? oursMode,string? theirs,string? theirsMode)>(StringComparer.Ordinal);
        foreach(var entry in text.Split('\0',StringSplitOptions.RemoveEmptyEntries))
        {
            var tab=entry.IndexOf('\t');
            if(tab<=0||tab==entry.Length-1)throw new InvalidDataException("Invalid Git conflict index entry.");
            var fields=entry[..tab].Split(' ');
            if(fields.Length!=3||!Sha(fields[1])||fields[2] is not ("1" or "2" or "3"))throw new InvalidDataException("Invalid Git conflict metadata.");
            var name=entry[(tab+1)..];entries.TryGetValue(name,out var value);
            if(fields[2]=="2")value=(fields[1],fields[0],value.theirs,value.theirsMode);
            if(fields[2]=="3")value=(value.ours,value.oursMode,fields[1],fields[0]);
            entries[name]=value;
        }
        return entries.OrderBy(e=>e.Key,StringComparer.Ordinal).Select(e=>new GitMergeConflict(e.Key,e.Value.ours,e.Value.oursMode,e.Value.theirs,e.Value.theirsMode)).ToArray();
    }
    public async Task<(GitConflictSide Ours,GitConflictSide Theirs)> ReadSidesAsync(string path,GitMergeConflict conflict,CancellationToken ct)
    {
        if(!(await ReadConflictsAsync(path,ct)).Contains(conflict))throw new InvalidOperationException("Conflict changed. Refresh the list.");
        var ours=await Side(path,conflict.Ours,conflict.OursMode,ct);
        var theirs=await Side(path,conflict.Theirs,conflict.TheirsMode,ct);
        if(!(await ReadConflictsAsync(path,ct)).Contains(conflict))throw new InvalidOperationException("Conflict changed while reading. Refresh the list.");
        return (ours,theirs);
    }
    private async Task<GitConflictSide> Side(string path,string? sha,string? mode,CancellationToken ct)
    {
        if(sha is null)return new("No file on this side (deleted or absent).",null,false);
        if(!Sha(sha)||mode is not ("100644" or "100755"))return new("Special file or submodule; text preview unavailable.",sha,false);
        const int max=256*1024;
        var size=await Output(path,["--no-replace-objects","cat-file","-s",sha],ct);
        if(!long.TryParse(size.Trim(),out var bytes)||bytes<0||bytes>max)return new("Large file; preview unavailable (256 KiB limit).",sha,false);
        var content=await Output(path,["--no-replace-objects","cat-file","blob",sha],ct);
        if(content.Contains('\uFFFD')||content.Any(c=>char.IsControl(c)&&c is not ('\n' or '\r' or '\t'))||Encoding.UTF8.GetByteCount(content)>max)
            return new("Binary or unsupported text encoding; preview unavailable.",sha,false);
        return new(content,sha,true);
    }
}

using System.Security.Cryptography;
using System.Text;
using RaayaGitDeploy.Core.Git;

namespace RaayaGitDeploy.Infrastructure.GitCli;

public sealed partial class GitMutationService
{
    private static readonly string[] EditorDiffOptions=["diff","--no-color","--no-ext-diff","--no-textconv","--no-renames","--binary"];
    private const int EditorMaxFiles=12,EditorMaxFileBytes=256*1024,EditorMaxDiffBytes=1024*1024,EditorMaxTotalDiffBytes=4*1024*1024;
    private static readonly string[] OperationMarkers=["MERGE_HEAD","CHERRY_PICK_HEAD","REVERT_HEAD","rebase-apply","rebase-merge","sequencer","BISECT_LOG"];

    public async Task VerifyEditorOperationContextAsync(GitRepositoryContext expected,CancellationToken token)
    {
        var git=new GitRepositoryService(_runner);
        await VerifyEditorContextAsync(git,expected,token);
        if((await git.GetWorkingTreeChangesAsync(expected.RootPath,token)).Any(c=>c.Kind==GitChangeKind.Conflicted))
            throw new InvalidOperationException("Resolve conflicts before committing or publishing from the editor.");
        if(await git.GetContextAsync(expected.RootPath,token)!=expected)
            throw new InvalidOperationException("Repository, branch or HEAD changed.");
    }

    public async Task<GitEditorCommitPreview> ReviewEditorCommitAsync(GitRepositoryContext expected,IReadOnlyList<string> paths,CancellationToken token)
    {
        ArgumentNullException.ThrowIfNull(expected);ArgumentNullException.ThrowIfNull(paths);
        var selected=paths.Distinct(StringComparer.Ordinal).ToArray();
        if(selected.Length is <1 or >EditorMaxFiles||selected.Length!=paths.Count)
            throw new InvalidOperationException("Select between one and twelve distinct files.");
        var git=new GitRepositoryService(_runner);
        await VerifyEditorContextAsync(git,expected,token);
        var changes=await git.GetWorkingTreeChangesAsync(expected.RootPath,token);
        if(changes.Any(c=>c.Kind==GitChangeKind.Conflicted))throw new InvalidOperationException("Resolve conflicts before committing from the editor.");
        var files=new List<GitEditorCommitFile>();long total=0;
        foreach(var path in selected)
        {
            var full=ValidateEditorRegularPath(expected.RootPath,path);
            var change=changes.SingleOrDefault(c=>c.Path==path);
            if(change is not {Kind:GitChangeKind.Modified,IsStaged:false,IsUnstaged:true,OriginalPath:null})
                throw new InvalidOperationException("Only a tracked, modified, unstaged regular file can be selected. Review or unstage staged changes separately: "+path);
            var entries=(await RunEditorOutputAsync(expected.RootPath,["--literal-pathspecs","ls-files","--stage","-z","--",path],token)).Split('\0',StringSplitOptions.RemoveEmptyEntries);
            if(entries.Length!=1||!entries[0].EndsWith(" 0\t"+path,StringComparison.Ordinal)||
                !(entries[0].StartsWith("100644 ",StringComparison.Ordinal)||entries[0].StartsWith("100755 ",StringComparison.Ordinal)))
                throw new InvalidOperationException("The selected index entry is not a single tracked regular file.");
            var hash=HashEditorFile(full);
            var diff=await RunEditorOutputAsync(expected.RootPath,["--literal-pathspecs",..EditorDiffOptions,expected.HeadSha,"--",path],token);
            var size=Encoding.UTF8.GetByteCount(diff);total+=size;
            if(string.IsNullOrWhiteSpace(diff)||diff.Contains("GIT binary patch",StringComparison.Ordinal)||size>EditorMaxDiffBytes||total>EditorMaxTotalDiffBytes)
                throw new InvalidOperationException("The selected diff is empty, binary or too large to review completely. Select fewer files or use the Git review: "+path);
            if(HashEditorFile(ValidateEditorRegularPath(expected.RootPath,path))!=hash)
                throw new InvalidOperationException("A selected file changed while reviewing it.");
            files.Add(new(path,hash,diff));
        }
        await VerifyEditorContextAsync(git,expected,token);
        return new(expected,files.AsReadOnly());
    }

    public async Task<GitRepositoryContext> CommitEditorSelectionAsync(GitEditorCommitPreview review,string message,CancellationToken token)
    {
        ArgumentNullException.ThrowIfNull(review);ArgumentException.ThrowIfNullOrWhiteSpace(message);
        var normalized=message.Trim();
        if(normalized.Length>4000||normalized.Any(c=>char.IsControl(c)&&c is not ('\n' or '\r' or '\t')))
            throw new InvalidOperationException("Commit message is invalid or too long.");
        var current=await ReviewEditorCommitAsync(review.Context,review.Files.Select(f=>f.Path).ToArray(),token);
        if(!review.Files.SequenceEqual(current.Files))
            throw new InvalidOperationException("A selected diff or saved file changed. Review again before creating a commit.");
        var root=review.Context.RootPath;
        // --only uses the explicitly reviewed tracked working-copy paths, not the
        // unrelated pre-existing staged index. Literal pathspecs never expand wildcards.
        var commit=await _runner.RunAsync(root,["--literal-pathspecs","commit","--only","-m",normalized,"--",..current.Files.Select(f=>f.Path)],token);
        if(commit.ExitCode!=0)
            throw new InvalidOperationException("Git declined the selected-file commit. Review the current repository and any hook or Git configuration errors before retrying.");
        // Git hooks/config or an external Git command can race the operation.
        // Never silently rebind or publish an unexpected resulting commit.
        var git=new GitRepositoryService(_runner);
        var next=await git.GetContextAsync(root,token);
        var parents=(await RunEditorOutputAsync(root,["rev-list","--parents","-n","1",next.HeadSha],token)).Trim().Split(' ',StringSplitOptions.RemoveEmptyEntries);
        var actualPaths=(await RunEditorOutputAsync(root,["diff-tree","--no-commit-id","--name-only","--no-renames","-z","-r",review.Context.HeadSha,next.HeadSha],token)).Split('\0',StringSplitOptions.RemoveEmptyEntries);
        var expectedPaths=current.Files.Select(f=>f.Path).ToHashSet(StringComparer.Ordinal);
        if(next.RootPath!=review.Context.RootPath||next.BranchName!=review.Context.BranchName||next.HeadSha==review.Context.HeadSha||
            parents.Length!=2||parents[0]!=next.HeadSha||parents[1]!=review.Context.HeadSha||actualPaths.Length!=expectedPaths.Count||!expectedPaths.SetEquals(actualPaths))
            throw new InvalidOperationException("Git reported a commit, but its exact parent or paths could not be verified. Reopen the workspace and inspect history; nothing was published.");
        foreach(var file in current.Files)
        {
            var diff=await RunEditorOutputAsync(root,["--literal-pathspecs",..EditorDiffOptions,review.Context.HeadSha,next.HeadSha,"--",file.Path],token);
            if(diff!=file.Diff||HashEditorFile(ValidateEditorRegularPath(root,file.Path))!=file.Sha256||
                !await git.IsSelectedHeadFileCleanAsync(root,next.HeadSha,file.Path,token))
                throw new InvalidOperationException("Git reported a commit, but its exact content could not be verified. Reopen the workspace and inspect history; nothing was published.");
        }
        if(await git.GetContextAsync(root,token)!=next)
            throw new InvalidOperationException("Git changed after the commit. Reopen the workspace and inspect history.");
        return next;
    }

    private async Task VerifyEditorContextAsync(GitRepositoryService git,GitRepositoryContext expected,CancellationToken token)
    {
        if(expected.BranchName.StartsWith("detached@",StringComparison.Ordinal)||await git.GetContextAsync(expected.RootPath,token)!=expected)
            throw new InvalidOperationException("Repository, branch or HEAD changed, or HEAD is detached. Reopen the editor before committing.");
        foreach(var marker in OperationMarkers)
        {
            var location=Path.GetFullPath((await RunEditorOutputAsync(expected.RootPath,["rev-parse","--git-path",marker],token)).Trim(),expected.RootPath);
            if(File.Exists(location)||Directory.Exists(location))throw new InvalidOperationException("Complete the existing Git operation before committing from the editor.");
        }
    }

    private async Task<string> RunEditorOutputAsync(string root,IReadOnlyList<string> args,CancellationToken token)
    {
        var result=await _runner.RunAsync(root,args,token);
        if(result.ExitCode!=0)throw new InvalidOperationException("Git could not verify the selected editor files. Refresh the repository and review again.");
        return result.StandardOutput;
    }
    private static string ValidateEditorRegularPath(string root,string relative)
    {
        if(string.IsNullOrWhiteSpace(relative)||relative.Contains('\\')||relative.Contains(':')||relative.Any(char.IsControl)||Path.IsPathRooted(relative))
            throw new InvalidOperationException("Choose a literal repository-relative file.");
        var full=Path.GetFullPath(root);
        if(File.GetAttributes(full).HasFlag(FileAttributes.ReparsePoint))throw new InvalidOperationException("Symbolic link or junction repository roots are not supported.");
        foreach(var part in relative.Split('/'))
        {
            if(part is "" or "." or ".."||part.TrimEnd(' ','.')!=part||part.Equals(".git",StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException("Unsafe repository-relative path.");
            full=Path.Combine(full,part);
            if(File.GetAttributes(full).HasFlag(FileAttributes.ReparsePoint))throw new InvalidOperationException("Symbolic links and junctions are not editable.");
        }
        if(!File.Exists(full)||File.GetAttributes(full).HasFlag(FileAttributes.Directory))throw new InvalidOperationException("The selected file is no longer a regular file.");
        return full;
    }
    private static string HashEditorFile(string path)
    {
        using var stream=new FileStream(path,FileMode.Open,FileAccess.Read,FileShare.Read);
        if(stream.Length>EditorMaxFileBytes)throw new InvalidOperationException("Selected file exceeds the editor size limit.");
        var bytes=new byte[(int)stream.Length];stream.ReadExactly(bytes);
        if(stream.ReadByte()!=-1)throw new InvalidOperationException("Selected file changed while reading.");
        return Convert.ToHexString(SHA256.HashData(bytes));
    }
}

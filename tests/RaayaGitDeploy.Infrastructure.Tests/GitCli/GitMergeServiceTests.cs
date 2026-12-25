using RaayaGitDeploy.Infrastructure.GitCli;

namespace RaayaGitDeploy.Infrastructure.Tests.GitCli;

public sealed class GitMergeServiceTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task DirtyCheckoutRestoresEditsAfterFastForwardOrDivergedMerge(bool diverged)
    {
        await using var repo=await Fixture.CreateAsync();
        if(diverged){File.WriteAllText(Path.Combine(repo.Local,"local-commit.txt"),"local");await repo.Commit(repo.Local,"local committed");}
        File.WriteAllText(Path.Combine(repo.Local,"notes.txt"),"staged");await repo.Git(repo.Local,"add","notes.txt");
        File.WriteAllText(Path.Combine(repo.Local,"notes.txt"),"unstaged");
        File.WriteAllText(Path.Combine(repo.Local,"new.txt"),"untracked");
        File.WriteAllText(Path.Combine(repo.Remote,"remote.txt"),"remote");await repo.Commit(repo.Remote,"upstream");await repo.Git(repo.Remote,"push");
        var service=new GitMergeService(repo.Runner);
        var result=await service.MergeAsync(await service.PrepareAsync(repo.Local,repo.Ct),repo.Ct);
        Assert.Empty(result.Conflicts);Assert.NotNull(result.BackupSha);
        Assert.Equal("unstaged",File.ReadAllText(Path.Combine(repo.Local,"notes.txt")));
        Assert.Equal("staged",await repo.Git(repo.Local,"show",":notes.txt"));
        Assert.Equal("untracked",File.ReadAllText(Path.Combine(repo.Local,"new.txt")));
        Assert.Equal("remote",File.ReadAllText(Path.Combine(repo.Local,"remote.txt")));
        Assert.Equal(result.BackupSha,(await repo.Git(repo.Local,"rev-parse","refs/stash")).Trim());
        Assert.Equal((await repo.Git(repo.Remote,"rev-parse","HEAD")).Trim(),(await repo.Git(repo.Local,"rev-parse","@{u}")).Trim());
        Assert.Equal((await repo.Git(repo.Remote,"rev-parse","HEAD")).Trim(),(await repo.Git(repo.Bare,"rev-parse","refs/heads/main")).Trim());
        if(diverged)Assert.Equal(3,(await repo.Git(repo.Local,"rev-list","--parents","-n","1","HEAD")).Trim().Split(' ').Length);
    }

    [Fact]
    public async Task DivergedConflictLeavesDirtyBackupUnappliedAndReadsExactIndexVersions()
    {
        await using var repo=await Fixture.CreateAsync();
        var file="conflict [literal].txt";
        File.WriteAllText(Path.Combine(repo.Local,file),"ours");await repo.Commit(repo.Local,"ours");
        File.WriteAllText(Path.Combine(repo.Remote,file),"theirs");await repo.Commit(repo.Remote,"theirs");await repo.Git(repo.Remote,"push");
        File.WriteAllText(Path.Combine(repo.Local,"notes.txt"),"local dirty notes");
        var service=new GitMergeService(repo.Runner);
        var result=await service.MergeAsync(await service.PrepareAsync(repo.Local,repo.Ct),repo.Ct);
        Assert.NotNull(result.BackupSha);
        var conflict=Assert.Single(result.Conflicts);Assert.Equal(file,conflict.Path);
        var sides=await service.ReadSidesAsync(repo.Local,conflict,repo.Ct);
        Assert.Equal("ours",sides.Ours.Text);Assert.Equal("theirs",sides.Theirs.Text);
        Assert.Equal("base notes",File.ReadAllText(Path.Combine(repo.Local,"notes.txt")));
        Assert.Equal("local dirty notes",await repo.Git(repo.Local,"show",result.BackupSha+":notes.txt"));
        await Assert.ThrowsAsync<InvalidOperationException>(()=>service.ReadSidesAsync(repo.Local,conflict with{Path="../outside"},repo.Ct));
        await Assert.ThrowsAsync<InvalidOperationException>(()=>service.PrepareAsync(repo.Local,repo.Ct));
    }

    [Fact]
    public async Task OverlappingDirtyEditsReportRestoreFailureAndKeepBackup()
    {
        await using var repo=await Fixture.CreateAsync();
        File.WriteAllText(Path.Combine(repo.Local,"notes.txt"),"dirty local");
        File.WriteAllText(Path.Combine(repo.Remote,"notes.txt"),"remote edited");await repo.Commit(repo.Remote,"remote edits");await repo.Git(repo.Remote,"push");
        var service=new GitMergeService(repo.Runner);
        var result=await service.MergeAsync(await service.PrepareAsync(repo.Local,repo.Ct),repo.Ct);
        Assert.NotNull(result.BackupSha);
        Assert.Contains("restoring local edits stopped",result.Message);
        Assert.Equal("dirty local",await repo.Git(repo.Local,"show",result.BackupSha+":notes.txt"));
        Assert.Equal(result.BackupSha,(await repo.Git(repo.Local,"rev-parse","refs/stash")).Trim());
    }

    [Fact]
    public async Task FailedStashDoesNotStartMergeOrTouchLocalEdits()
    {
        await using var repo=await Fixture.CreateAsync();
        File.WriteAllText(Path.Combine(repo.Local,"notes.txt"),"dirty local");
        File.WriteAllText(Path.Combine(repo.Remote,"remote.txt"),"upstream");await repo.Commit(repo.Remote,"remote");await repo.Git(repo.Remote,"push");
        var runner=new FailStashRunner(repo.Runner);
        var service=new GitMergeService(runner);
        var plan=await service.PrepareAsync(repo.Local,repo.Ct);
        var result=await service.MergeAsync(plan,repo.Ct);
        Assert.Null(result.BackupSha);
        Assert.Contains("Merge did not start",result.Message);
        Assert.Equal("dirty local",File.ReadAllText(Path.Combine(repo.Local,"notes.txt")));
        Assert.Equal(plan.Head,(await repo.Git(repo.Local,"rev-parse","HEAD")).Trim());
        Assert.False(File.Exists(Path.Combine(repo.Local,"remote.txt")));
    }

    private sealed class FailStashRunner(IGitProcessRunner inner):IGitProcessRunner
    {
        public Task<GitCommandResult> RunAsync(string directory,IReadOnlyList<string> args,CancellationToken ct)
            =>args.Count>=2&&args[0]=="stash"&&args[1]=="push"
                ?Task.FromResult(new GitCommandResult(1,"","Synthetic stash failure"))
                :inner.RunAsync(directory,args,ct);
    }

    private sealed class Fixture : IAsyncDisposable
    {
        public CancellationToken Ct=>TestContext.Current.CancellationToken;
        public GitProcessRunner Runner{get;}=new();
        private string Root{get;}=Path.Combine(Path.GetTempPath(),"rgd-merge-"+Guid.NewGuid().ToString("N"));
        public string Bare=>Path.Combine(Root,"upstream.git");
        public string Remote=>Path.Combine(Root,"publisher");
        public string Local=>Path.Combine(Root,"local");
        public async Task<string> Git(string dir,params string[] args)
        {
            var result=await Runner.RunAsync(dir,args,Ct);
            Assert.True(result.ExitCode==0,result.StandardError);
            return result.StandardOutput;
        }
        public Task<string> Commit(string dir,string message)=>CommitCore(dir,message);
        private async Task<string> CommitCore(string dir,string message){await Git(dir,"add","-A");return await Git(dir,"commit","-m",message);}
        public static async Task<Fixture> CreateAsync()
        {
            var f=new Fixture();Directory.CreateDirectory(f.Root);
            try{
                var bare=Path.Combine(f.Root,"upstream.git");
                await f.Git(f.Root,"init","--bare","--initial-branch=main",bare);
                await f.Git(f.Root,"clone",bare,f.Remote);
                await f.Git(f.Remote,"config","user.name","Test");await f.Git(f.Remote,"config","user.email","test@example.invalid");
                File.WriteAllText(Path.Combine(f.Remote,"notes.txt"),"base notes");
                File.WriteAllText(Path.Combine(f.Remote,"conflict [literal].txt"),"base");
                await f.Commit(f.Remote,"initial");await f.Git(f.Remote,"push","-u","origin","main");
                await f.Git(f.Root,"clone",bare,f.Local);
                await f.Git(f.Local,"config","user.name","Test");await f.Git(f.Local,"config","user.email","test@example.invalid");
                return f;
            }catch{await f.DisposeAsync();throw;}
        }
        public ValueTask DisposeAsync()
        {
            if(Directory.Exists(Root))
            {
                // Git object files can be read-only on Windows. The fixture exclusively owns this random temp directory.
                foreach(var file in Directory.EnumerateFiles(Root,"*",SearchOption.AllDirectories))
                    File.SetAttributes(file,File.GetAttributes(file)&~FileAttributes.ReadOnly);
                Directory.Delete(Root,true);
            }
            return ValueTask.CompletedTask;
        }
    }
}

using RaayaGitDeploy.Core.Git;
using RaayaGitDeploy.Infrastructure.GitCli;

namespace RaayaGitDeploy.Infrastructure.Tests.GitCli;

public sealed class GitInteractiveSyncTests
{
    [Fact]
    public async Task FetchPreviewAndPullOnlyShowCommittedFilesAndPreserveLocalFiles()
    {
        var token = TestContext.Current.CancellationToken;
        var root = Path.Combine(Path.GetTempPath(), $"rd-sync-{Guid.NewGuid():N}");
        Directory.CreateDirectory(root);
        var runner = new GitProcessRunner();
        async Task Run(string path, params string[] args)
        {
            var result = await runner.RunAsync(path, args, token);
            Assert.True(result.ExitCode == 0, result.StandardError);
        }
        try
        {
            var upstream = Path.Combine(root, "origin.git");
            var writer = Path.Combine(root, "writer");
            var reader = Path.Combine(root, "reader");
            await Run(root, "init", "--bare", "-b", "main", upstream);
            await Run(root, "clone", upstream, writer);
            await Run(writer, "config", "user.email", "test@example.invalid");
            await Run(writer, "config", "user.name", "Test");
            await File.WriteAllTextAsync(Path.Combine(writer, "app.txt"), "before\n", token);
            await Run(writer, "add", "app.txt");
            await Run(writer, "commit", "-m", "baseline");
            await Run(writer, "push", "-u", "origin", "main");
            await Run(root, "clone", upstream, reader);
            Directory.CreateDirectory(Path.Combine(reader, ".idea"));
            var local = Path.Combine(reader, ".idea", "workspace.xml");
            await File.WriteAllTextAsync(local, "local only", token);
            var git = new GitRepositoryService(runner);
            var sync = new GitUpdateService(runner);
            var before = await git.GetContextAsync(reader, token);
            await File.WriteAllTextAsync(Path.Combine(writer, "app.txt"), "after\n", token);
            await Run(writer, "add", "app.txt");
            await Run(writer, "commit", "-m", "remote change");
            await Run(writer, "push");

            var fetched = await sync.FetchAsync(reader, token);
            Assert.Equal(1, fetched.Behind);
            Assert.Equal(0, fetched.Ahead);
            Assert.Equal(before, await git.GetContextAsync(reader, token));
            Assert.Equal("before\n", (await File.ReadAllTextAsync(Path.Combine(reader, "app.txt"), token)).Replace("\r\n", "\n"));
            Assert.Equal("app.txt", Assert.Single(await git.GetChangesBetweenAsync(reader, fetched.MergeBase, fetched.UpstreamHead, token)).Path);
            Assert.Contains("+after", await git.GetDiffBetweenAsync(reader, fetched.MergeBase, fetched.UpstreamHead, "app.txt", token));

            var pull = await sync.PullInteractiveAsync(reader, token);
            Assert.True(pull.Changed);
            Assert.Equal(before.HeadSha, pull.OldHead);
            Assert.Equal(fetched.UpstreamHead, pull.NewHead);
            Assert.Equal("app.txt", Assert.Single(await git.GetChangesBetweenAsync(reader, pull.OldHead, pull.NewHead, token)).Path);
            Assert.Equal("local only", await File.ReadAllTextAsync(local, token));
            Assert.Equal(GitChangeKind.Untracked, Assert.Single(await git.GetWorkingTreeChangesAsync(reader, token)).Kind);
            Assert.True(await git.IsAncestorAsync(reader, pull.OldHead, pull.NewHead, token));
            Assert.False(await git.IsAncestorAsync(reader, pull.NewHead, pull.OldHead, token));
            await Assert.ThrowsAsync<InvalidOperationException>(() => sync.UpdateFastForwardOnlyAsync(reader, token));

            await File.WriteAllTextAsync(Path.Combine(reader, "app.txt"), "tracked edit", token);
            await Assert.ThrowsAsync<InvalidOperationException>(() => sync.PullInteractiveAsync(reader, token));
            Assert.Equal("tracked edit", await File.ReadAllTextAsync(Path.Combine(reader, "app.txt"), token));
            await Run(reader, "restore", "app.txt");
            await File.WriteAllTextAsync(Path.Combine(writer, "collision.txt"), "remote", token);
            await Run(writer, "add", "collision.txt");
            await Run(writer, "commit", "-m", "collision");
            await Run(writer, "push");
            await File.WriteAllTextAsync(Path.Combine(reader, "collision.txt"), "local", token);
            await Assert.ThrowsAsync<InvalidOperationException>(() => sync.PullInteractiveAsync(reader, token));
            Assert.Equal("local", await File.ReadAllTextAsync(Path.Combine(reader, "collision.txt"), token));
            Assert.Equal(pull.NewHead, (await git.GetContextAsync(reader, token)).HeadSha);
        }
        finally
        {
            foreach (var file in Directory.EnumerateFiles(root, "*", SearchOption.AllDirectories))
                File.SetAttributes(file, FileAttributes.Normal);
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public async Task HistoryFetchAndSwitchCreateTrackingBranchSafelyAndPreserveLocalFiles()
    {
        var token = TestContext.Current.CancellationToken;
        var root = Path.Combine(Path.GetTempPath(), $"rd-ref-{Guid.NewGuid():N}");
        Directory.CreateDirectory(root);
        var runner = new GitProcessRunner();
        async Task<string> Run(string path, params string[] args)
        {
            var result = await runner.RunAsync(path, args, token);
            Assert.True(result.ExitCode == 0, result.StandardError);
            return result.StandardOutput.Trim();
        }

        try
        {
            var upstream = Path.Combine(root, "origin.git");
            var writer = Path.Combine(root, "writer");
            var reader = Path.Combine(root, "reader");
            await Run(root, "init", "--bare", "-b", "main", upstream);
            await Run(root, "clone", upstream, writer);
            await Run(writer, "config", "user.email", "test@example.invalid");
            await Run(writer, "config", "user.name", "Test");
            await File.WriteAllTextAsync(Path.Combine(writer, "app.txt"), "base", token);
            await Run(writer, "add", "app.txt"); await Run(writer, "commit", "-m", "baseline"); await Run(writer, "push", "-u", "origin", "main");
            await Run(root, "clone", upstream, reader);
            await Run(reader, "branch", "--unset-upstream"); // Fetch must not depend on current upstream.
            var untouched = Path.Combine(reader, "local.txt");
            await File.WriteAllTextAsync(untouched, "local", token);
            await Run(writer, "switch", "-c", "feat/new");
            await File.WriteAllTextAsync(Path.Combine(writer, "app.txt"), "branch", token);
            await Run(writer, "add", "app.txt"); await Run(writer, "commit", "-m", "branch"); await Run(writer, "push", "-u", "origin", "feat/new");

            var git = new GitRepositoryService(runner);
            var sync = new GitUpdateService(runner);
            var before = await git.GetContextAsync(reader, token);
            Assert.DoesNotContain("refs/remotes/origin/feat/new", await git.GetHistoryRefsAsync(reader, token));
            await sync.FetchHistoryRefsAsync(reader, token);
            Assert.Contains("refs/remotes/origin/feat/new", await git.GetHistoryRefsAsync(reader, token));
            Assert.Equal(before, await git.GetContextAsync(reader, token));
            Assert.Equal("base", await File.ReadAllTextAsync(Path.Combine(reader,"app.txt"),token));
            await Assert.ThrowsAsync<InvalidOperationException>(() => sync.SwitchHistoryRefAsync(reader,"HEAD",true,token));

            var switched = await sync.SwitchHistoryRefAsync(reader,"refs/remotes/origin/feat/new",true,token);
            Assert.True(switched.Created); Assert.Equal("feat/new",switched.Branch);
            Assert.Equal("refs/remotes/origin/feat/new", await Run(reader,"rev-parse","--symbolic-full-name","@{u}"));
            Assert.Contains("refs/heads/feat/new", await git.GetHistoryRefsAsync(reader,token));
            Assert.Equal("local",await File.ReadAllTextAsync(untouched,token));
            await File.WriteAllTextAsync(Path.Combine(writer,"app.txt"),"updated",token);
            await Run(writer,"add","app.txt"); await Run(writer,"commit","-m","updated"); await Run(writer,"push");
            var pull=await sync.PullInteractiveAsync(reader,token);
            Assert.True(pull.Changed);Assert.Equal(switched.Head,pull.OldHead);
            Assert.Equal("updated",await File.ReadAllTextAsync(Path.Combine(reader,"app.txt"),token));
            await Run(reader,"switch","main");
            var localSwitch=await sync.SwitchHistoryRefAsync(reader,"refs/remotes/origin/feat/new",true,token);
            Assert.False(localSwitch.Created); Assert.Equal("feat/new",localSwitch.Branch);
            await File.WriteAllTextAsync(Path.Combine(reader,"app.txt"),"dirty",token);
            await Assert.ThrowsAsync<InvalidOperationException>(()=>sync.SwitchHistoryRefAsync(reader,"refs/heads/main",false,token));
            Assert.Equal("dirty",await File.ReadAllTextAsync(Path.Combine(reader,"app.txt"),token));
            await Run(reader,"restore","app.txt");

            await Run(writer,"switch","-c","feat/conflict"); await Run(writer,"push","-u","origin","feat/conflict");
            await sync.FetchHistoryRefsAsync(reader,token);
            await Run(reader,"branch","feat/conflict","main");
            var conflict=await Assert.ThrowsAsync<InvalidOperationException>(()=>sync.SwitchHistoryRefAsync(reader,"refs/remotes/origin/feat/conflict",false,token));
            Assert.Contains("will not be overwritten",conflict.Message);
            Assert.Equal("feat/new", (await git.GetContextAsync(reader,token)).BranchName);
            Assert.Equal("local",await File.ReadAllTextAsync(untouched,token));
            await Assert.ThrowsAsync<InvalidOperationException>(()=>sync.SwitchHistoryRefAsync(reader,"refs/remotes/origin/HEAD",false,token));
            await Assert.ThrowsAsync<InvalidOperationException>(()=>sync.SwitchHistoryRefAsync(reader,"HEAD~1",false,token));
        }
        finally
        {
            foreach(var file in Directory.EnumerateFiles(root,"*",SearchOption.AllDirectories)) File.SetAttributes(file,FileAttributes.Normal);
            Directory.Delete(root,recursive:true);
        }
    }
}

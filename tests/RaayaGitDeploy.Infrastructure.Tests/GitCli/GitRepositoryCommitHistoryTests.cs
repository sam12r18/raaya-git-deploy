using RaayaGitDeploy.Infrastructure.GitCli;

namespace RaayaGitDeploy.Infrastructure.Tests.GitCli;

public sealed class GitRepositoryCommitHistoryTests
{
    [Fact]
    public async Task GetRecentCommitsAsync_ReturnsNewestFirst_WithUnicodeMetadata()
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        var root = Path.Combine(Path.GetTempPath(), $"rgd-{Guid.NewGuid():N}");
        Directory.CreateDirectory(root);

        try
        {
            var runner = new GitProcessRunner();
            await runner.RunAsync(root, ["init", "-b", "main"], cancellationToken);
            await runner.RunAsync(root, ["config", "user.email", "test@example.invalid"], cancellationToken);
            await runner.RunAsync(root, ["config", "user.name", "سروش تست"], cancellationToken);

            await File.WriteAllTextAsync(Path.Combine(root, "one.txt"), "one\n", cancellationToken);
            await runner.RunAsync(root, ["add", "one.txt"], cancellationToken);
            await runner.RunAsync(root, ["commit", "-m", "اولین کامیت"], cancellationToken);

            await File.WriteAllTextAsync(Path.Combine(root, "two.txt"), "two\n", cancellationToken);
            await runner.RunAsync(root, ["add", "two.txt"], cancellationToken);
            await runner.RunAsync(root, ["commit", "-m", "second | subject % marker"], cancellationToken);

            var service = new GitRepositoryService(runner);
            var commits = await service.GetRecentCommitsAsync(root, 2, cancellationToken);

            Assert.Equal(2, commits.Count);
            Assert.Equal("second | subject % marker", commits[0].Subject);
            Assert.Equal("اولین کامیت", commits[1].Subject);
            Assert.Equal("سروش تست", commits[0].AuthorName);
            Assert.Matches("^[0-9a-f]{40}$", commits[0].Sha);
            Assert.Equal(commits[0].Sha[..8], commits[0].ShortSha);
            Assert.NotEqual(default, commits[0].AuthorDate);
        }
        finally
        {
            DeleteDirectory(root);
        }
    }

    [Fact]
    public async Task BrowseBranchHistoryDoesNotChangeCheckedOutBranch()
    {
        var token = TestContext.Current.CancellationToken;
        var root = Path.Combine(Path.GetTempPath(), $"rgd-{Guid.NewGuid():N}");
        Directory.CreateDirectory(root);
        var runner = new GitProcessRunner();
        async Task<string> Git(params string[] args)
        {
            var result = await runner.RunAsync(root, args, token);
            Assert.True(result.ExitCode == 0, result.StandardError);
            return result.StandardOutput.Trim();
        }
        try
        {
            await Git("init", "-b", "main");
            await Git("config", "user.name", "Test");
            await Git("config", "user.email", "test@example.invalid");
            await Git("config", "commit.gpgsign", "false");
            await Git("commit", "--allow-empty", "-m", "base");
            await Git("switch", "-c", "review");
            await Git("commit", "--allow-empty", "-m", "review only");
            await Git("switch", "main");
            var service = new GitRepositoryService(runner);
            var refs = await service.GetHistoryRefsAsync(root, token);
            Assert.Contains("refs/heads/main", refs);
            Assert.Contains("refs/heads/review", refs);
            var commits = await service.GetRecentCommitsForRefAsync(root, "refs/heads/review", 10, token);
            Assert.Equal("review only", commits[0].Subject);
            Assert.Equal("main", await Git("branch", "--show-current"));
        }
        finally { DeleteDirectory(root); }
    }

    [Fact]
    public async Task HistoryCarriesRealParentEdgesAcrossMergeAndHistoryBoundary()
    {
        var token = TestContext.Current.CancellationToken;
        var root = Path.Combine(Path.GetTempPath(), $"rgd-graph-{Guid.NewGuid():N}");
        Directory.CreateDirectory(root);
        var runner = new GitProcessRunner();
        async Task<string> Git(params string[] args)
        {
            var result = await runner.RunAsync(root, args, token);
            Assert.True(result.ExitCode == 0, result.StandardError);
            return result.StandardOutput.Trim();
        }
        try
        {
            await Git("init", "-b", "main");
            await Git("config", "user.name", "Test");
            await Git("config", "user.email", "test@example.invalid");
            await Git("commit", "--allow-empty", "-m", "root");
            var rootSha = await Git("rev-parse", "HEAD");
            await Git("switch", "-c", "side");
            await Git("commit", "--allow-empty", "-m", "side");
            var side = await Git("rev-parse", "HEAD");
            await Git("switch", "main");
            await Git("commit", "--allow-empty", "-m", "main");
            var main = await Git("rev-parse", "HEAD");
            await Git("merge", "--no-ff", "side", "-m", "merge");
            var service = new GitRepositoryService(runner);
            var commits = await service.GetRecentCommitsAsync(root, 10, token);
            Assert.Equal(4, commits.Count);
            Assert.Equal(new[]{main,side}, commits[0].ParentShas);
            Assert.Equal(rootSha, commits[^1].Sha);
            Assert.Empty(commits[^1].ParentShas);
            Assert.Equal(2, commits[0].Graph.Lines.Count(l=>l.FromY==0.5 && l.ToY==1));
            Assert.True(commits.Max(c=>c.Graph.LaneCount)>=2);
            for (var i=0;i<commits.Count-1;i++)
            {
                var bottom=commits[i].Graph.Lines.Where(l=>l.ToY==1).Select(l=>(l.ToLane,l.ColorIndex)).Distinct().Order().ToArray();
                var top=commits[i+1].Graph.Lines.Where(l=>l.FromY==0).Select(l=>(l.FromLane,l.ColorIndex)).Distinct().Order().ToArray();
                Assert.Equal(bottom,top);
            }
            var limited = await service.GetRecentCommitsAsync(root, 1, token);
            Assert.Equal(2, limited[0].Graph.Lines.Count(l=>l.ToY==1));
        }
        finally { DeleteDirectory(root); }
    }

    [Theory]
    [InlineData(0)]
    [InlineData(201)]
    public async Task GetRecentCommitsAsync_RejectsLimitOutsideSupportedRange(int limit)
    {
        var service = new GitRepositoryService(new GitProcessRunner());

        await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() =>
            service.GetRecentCommitsAsync(Path.GetTempPath(), limit, TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task RemoteHistoryCountsOnlyCommitsMissingFromItsCorrespondingLocalBranch()
    {
        var token=TestContext.Current.CancellationToken;
        var root=Path.Combine(Path.GetTempPath(),$"rgd-incoming-{Guid.NewGuid():N}");
        Directory.CreateDirectory(root);
        var runner=new GitProcessRunner();
        async Task<string> Git(params string[] args)
        {
            var result=await runner.RunAsync(root,args,token);
            Assert.True(result.ExitCode==0,result.StandardError);return result.StandardOutput.Trim();
        }
        try
        {
            await Git("init","-b","main");await Git("config","user.name","Test");await Git("config","user.email","test@example.invalid");
            await Git("commit","--allow-empty","-m","base");
            var common=await Git("rev-parse","HEAD");
            await Git("branch","review");
            await Git("remote","add","origin",root);
            await Git("config","branch.review.remote","origin");
            await Git("config","branch.review.merge","refs/heads/review");
            await Git("switch","-c","remote-work","review");
            await Git("commit","--allow-empty","-m","incoming");
            var incoming=await Git("rev-parse","HEAD");
            await Git("update-ref","refs/remotes/origin/review",incoming);
            await Git("update-ref","refs/remotes/origin/other",incoming);
            await Git("switch","main");
            await Git("commit","--allow-empty","-m","unrelated main");
            var before=await Git("rev-parse","HEAD");
            var service=new GitRepositoryService(runner);
            var remote=await service.GetHistoryRefStatusAsync(root,"refs/remotes/origin/review",100,token);
            Assert.NotNull(remote);
            Assert.Equal("refs/heads/review",remote.LocalRef);
            Assert.Equal(0,remote.Ahead);Assert.Equal(1,remote.Behind);
            Assert.Equal(new[]{incoming},remote.IncomingCommitShas);
            Assert.DoesNotContain(common,remote.IncomingCommitShas);
            var local=await service.GetHistoryRefStatusAsync(root,"refs/heads/review",100,token);
            Assert.NotNull(local);Assert.Equal(1,local.Behind);Assert.Empty(local.IncomingCommitShas);
            var unmatched=await service.GetHistoryRefStatusAsync(root,"refs/remotes/origin/other",100,token);
            Assert.NotNull(unmatched);Assert.False(unmatched.IsCompared);Assert.Empty(unmatched.IncomingCommitShas);
            Assert.Equal(before,await Git("rev-parse","HEAD"));Assert.Equal("main",await Git("branch","--show-current"));
        }
        finally{DeleteDirectory(root);}
    }

    private static void DeleteDirectory(string path)
    {
        if (!Directory.Exists(path)) return;
        foreach (var file in Directory.EnumerateFiles(path, "*", SearchOption.AllDirectories))
            File.SetAttributes(file, FileAttributes.Normal);
        foreach (var directory in Directory.EnumerateDirectories(path, "*", SearchOption.AllDirectories)
                     .OrderByDescending(static directory => directory.Length))
            File.SetAttributes(directory, FileAttributes.Normal);
        File.SetAttributes(path, FileAttributes.Normal);
        Directory.Delete(path, recursive: true);
    }
}

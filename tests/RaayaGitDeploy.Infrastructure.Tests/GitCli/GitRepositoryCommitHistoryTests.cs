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

    [Fact]
    public async Task DateOrderedParallelLanesAndVisibleRemoteMembershipRemainExact()
    {
        var ct=TestContext.Current.CancellationToken;
        var root=Path.Combine(Path.GetTempPath(),$"rgd-interleaved-{Guid.NewGuid():N}");
        Directory.CreateDirectory(root);
        var runner=new GitProcessRunner();
        async Task<string> Git(params string[] args)
        {
            var result=await runner.RunAsync(root,args,ct);
            Assert.True(result.ExitCode==0,result.StandardError);
            return result.StandardOutput.Trim();
        }
        try
        {
            await Git("init","-b","main");await Git("config","user.name","Test");await Git("config","user.email","test@example.invalid");
            var tree=await Git("write-tree");
            async Task<string> Commit(string subject,int minute,params string[] parents)
            {
                // Committer timestamps are deterministic and scoped to this temporary process.
                var start=new System.Diagnostics.ProcessStartInfo("git"){WorkingDirectory=root,RedirectStandardOutput=true,RedirectStandardError=true,UseShellExecute=false};
                foreach(var arg in new[]{"commit-tree",tree,"-m",subject}.Concat(parents.SelectMany(parent=>new[]{"-p",parent})))start.ArgumentList.Add(arg);
                var date=$"2026-01-01T00:{minute:00}:00+00:00";
                start.Environment["GIT_AUTHOR_DATE"]=date;start.Environment["GIT_COMMITTER_DATE"]=date;
                using var process=System.Diagnostics.Process.Start(start)!;
                var output=await process.StandardOutput.ReadToEndAsync(ct);var error=await process.StandardError.ReadToEndAsync(ct);
                await process.WaitForExitAsync(ct);Assert.True(process.ExitCode==0,error);
                return output.Trim();
            }
            var common=await Commit("base",0);
            var a1=await Commit("local-old",10,common);
            var b0=await Commit("remote-older",15,common);
            var b1=await Commit("remote-old",20,b0);
            var a2=await Commit("local-new",30,a1);
            var b2=await Commit("remote-new",40,b1);
            var merge=await Commit("merge",50,a2,b2);
            await Git("update-ref","refs/heads/main",a2);
            await Git("remote","add","origin",root);await Git("config","branch.main.remote","origin");await Git("config","branch.main.merge","refs/heads/main");
            await Git("update-ref","refs/remotes/origin/main",merge);
            var service=new GitRepositoryService(runner);
            var commits=await service.GetRecentCommitsForRefAsync(root,"refs/remotes/origin/main",10,ct);
            Assert.Equal(new[]{merge,b2,a2,b1,b0,a1,common},commits.Select(c=>c.Sha));
            Assert.True(commits.Max(c=>c.Graph.LaneCount)>=2);
            var index=commits.Select((c,i)=>(c.Sha,i)).ToDictionary(x=>x.Sha,x=>x.i);
            foreach(var c in commits)
                foreach(var parent in c.ParentShas)Assert.True(index[c.Sha]<index[parent]);
            for(var i=0;i<commits.Count-1;i++)
            {
                var bottom=commits[i].Graph.Lines.Where(l=>l.ToY==1).Select(l=>(l.ToLane,l.ColorIndex)).Distinct().Order().ToArray();
                var top=commits[i+1].Graph.Lines.Where(l=>l.FromY==0).Select(l=>(l.FromLane,l.ColorIndex)).Distinct().Order().ToArray();
                Assert.Equal(bottom,top);
            }
            var limited=await service.GetHistoryRefStatusAsync(root,"refs/remotes/origin/main",3,ct);
            Assert.NotNull(limited);Assert.Equal(4,limited.Behind);
            Assert.Equal(new[]{merge,b2},limited.IncomingCommitShas);
            Assert.Equal(new[]{a2},limited.KnownLocalCommitShas);
            var full=await service.GetHistoryRefStatusAsync(root,"refs/remotes/origin/main",10,ct);
            Assert.Equal(new[]{merge,b2,b1,b0},full!.IncomingCommitShas);
            Assert.Equal(new[]{a2,a1,common},full.KnownLocalCommitShas);
            // Browsing never checks out or changes the local branch.
            Assert.Equal(a2,await Git("rev-parse","HEAD"));
        }
        finally{DeleteDirectory(root);}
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

using RaayaGitDeploy.Infrastructure.GitCli;

namespace RaayaGitDeploy.Infrastructure.Tests.GitCli;

public sealed class GitMutationServiceTests
{
    [Fact]
    public async Task StageUnstageAndCommitStagedAsync_MutatesRealRepositoryExplicitly()
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        var root = Path.Combine(Path.GetTempPath(), $"rgd-mutation-{Guid.NewGuid():N}");
        Directory.CreateDirectory(root);

        try
        {
            var runner = new GitProcessRunner();
            await RunAsync(runner, root, ["init", "-b", "main"], cancellationToken);
            await RunAsync(runner, root, ["config", "user.email", "test@example.invalid"], cancellationToken);
            await RunAsync(runner, root, ["config", "user.name", "Raaya Test"], cancellationToken);
            await File.WriteAllTextAsync(Path.Combine(root, "app.txt"), "initial\n", cancellationToken);
            await RunAsync(runner, root, ["add", "app.txt"], cancellationToken);
            await RunAsync(runner, root, ["commit", "-m", "initial"], cancellationToken);

            await File.WriteAllTextAsync(Path.Combine(root, "app.txt"), "changed\n", cancellationToken);
            var service = new GitMutationService(runner);

            await service.StageAsync(root, ["app.txt"], cancellationToken);
            var staged = await runner.RunAsync(root, ["diff", "--cached", "--name-only"], cancellationToken);
            Assert.Equal("app.txt", staged.StandardOutput.Trim());

            await service.UnstageAsync(root, ["app.txt"], cancellationToken);
            var unstaged = await runner.RunAsync(root, ["diff", "--cached", "--name-only"], cancellationToken);
            Assert.True(string.IsNullOrWhiteSpace(unstaged.StandardOutput));

            await service.StageAsync(root, ["app.txt"], cancellationToken);
            var sha = await service.CommitStagedAsync(root, "real workbench commit", cancellationToken);
            var subject = await runner.RunAsync(root, ["log", "-1", "--format=%s"], cancellationToken);

            Assert.Matches("^[0-9a-f]{40}$", sha);
            Assert.Equal("real workbench commit", subject.StandardOutput.Trim());
        }
        finally
        {
            try { Directory.Delete(root, recursive: true); } catch { }
        }
    }

    [Fact]
    public async Task StageAsync_RejectsPathTraversalBeforeGitMutation()
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        var root = Path.Combine(Path.GetTempPath(), $"rgd-mutation-{Guid.NewGuid():N}");
        Directory.CreateDirectory(root);

        try
        {
            var runner = new GitProcessRunner();
            await RunAsync(runner, root, ["init", "-b", "main"], cancellationToken);
            var service = new GitMutationService(runner);

            await Assert.ThrowsAsync<ArgumentException>(() =>
                service.StageAsync(root, ["../outside.txt"], cancellationToken));
        }
        finally
        {
            try { Directory.Delete(root, recursive: true); } catch { }
        }
    }

    [Fact]
    public async Task PushCurrentBranchOnlyUsesConfiguredUpstreamAndNeverForcePushes()
    {
        var ct=TestContext.Current.CancellationToken;
        var folder=Path.Combine(Path.GetTempPath(),Guid.NewGuid().ToString("N"));
        var root=Path.Combine(folder,"local");var bare=Path.Combine(folder,"remote");
        Directory.CreateDirectory(root);Directory.CreateDirectory(bare);
        try{
            var runner=new GitProcessRunner();var service=new GitMutationService(runner);
            await RunAsync(runner,bare,["init","--bare","-b","main"],ct);
            await RunAsync(runner,root,["init","-b","main"],ct);
            await RunAsync(runner,root,["config","user.email","sample@example.invalid"],ct);
            await RunAsync(runner,root,["config","user.name","Sample"],ct);
            await File.WriteAllTextAsync(Path.Combine(root,"file.txt"),"one",ct);
            await service.StageAsync(root,["file.txt"],ct);var first=await service.CommitStagedAsync(root,"first",ct);
            await Assert.ThrowsAsync<InvalidOperationException>(()=>service.PushCurrentBranchAsync(root,"main",first,ct));
            await RunAsync(runner,root,["remote","add","origin",bare],ct);
            await RunAsync(runner,root,["push","-u","origin","main"],ct);
            await File.WriteAllTextAsync(Path.Combine(root,"file.txt"),"two",ct);
            await service.StageAsync(root,["file.txt"],ct);var second=await service.CommitStagedAsync(root,"second",ct);
            await Assert.ThrowsAsync<InvalidOperationException>(()=>service.PushCurrentBranchAsync(root,"main",first,ct));
            await service.PushCurrentBranchAsync(root,"main",second,ct);
            Assert.Equal(second,(await runner.RunAsync(bare,["rev-parse","refs/heads/main"],ct)).StandardOutput.Trim());
            await RunAsync(runner,root,["reset","--hard",first],ct); // local synthetic fixture only
            await Assert.ThrowsAsync<InvalidOperationException>(()=>service.PushCurrentBranchAsync(root,"main",first,ct));
            Assert.Equal(second,(await runner.RunAsync(bare,["rev-parse","refs/heads/main"],ct)).StandardOutput.Trim());
        }finally{
            // Git on Windows can leave loose objects read-only. Clear attributes only
            // in this test's unique temporary local/remote repositories.
            if (Directory.Exists(folder))
            {
                foreach (var file in Directory.EnumerateFiles(folder, "*", SearchOption.AllDirectories))
                    File.SetAttributes(file, File.GetAttributes(file) & ~FileAttributes.ReadOnly);
                Directory.Delete(folder, recursive: true);
            }
        }
    }

    private static async Task RunAsync(GitProcessRunner runner, string root, IReadOnlyList<string> arguments, CancellationToken cancellationToken)
    {
        var result = await runner.RunAsync(root, arguments, cancellationToken);
        Assert.True(result.ExitCode == 0, result.StandardError);
    }
}

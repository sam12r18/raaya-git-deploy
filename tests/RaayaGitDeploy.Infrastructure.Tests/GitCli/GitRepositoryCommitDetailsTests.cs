using System.Diagnostics;
using RaayaGitDeploy.Core.Git;
using RaayaGitDeploy.Infrastructure.GitCli;

namespace RaayaGitDeploy.Infrastructure.Tests.GitCli;

public sealed class GitRepositoryCommitDetailsTests : IDisposable
{
    private readonly string _repositoryPath = Path.Combine(Path.GetTempPath(), $"raaya-git-details-{Guid.NewGuid():N}");

    [Fact]
    public async Task GetCommitChangesAsync_ReturnsAddedModifiedDeletedAndRenamedFiles()
    {
        Directory.CreateDirectory(_repositoryPath);
        RunGit("init");
        RunGit("config", "user.name", "Commit Detail Tester");
        RunGit("config", "user.email", "details@example.test");

        File.WriteAllText(Path.Combine(_repositoryPath, "modified.txt"), "before\n");
        File.WriteAllText(Path.Combine(_repositoryPath, "deleted.txt"), "delete me\n");
        File.WriteAllText(Path.Combine(_repositoryPath, "old-name.txt"), "rename me\n");
        RunGit("add", ".");
        RunGit("commit", "-m", "baseline");

        File.WriteAllText(Path.Combine(_repositoryPath, "modified.txt"), "after\n");
        File.Delete(Path.Combine(_repositoryPath, "deleted.txt"));
        File.Move(Path.Combine(_repositoryPath, "old-name.txt"), Path.Combine(_repositoryPath, "new-name.txt"));
        File.WriteAllText(Path.Combine(_repositoryPath, "added.txt"), "added\n");
        RunGit("add", "-A");
        RunGit("commit", "-m", "details");
        var commitSha = RunGit("rev-parse", "HEAD").Trim();

        var service = new GitRepositoryService(new GitProcessRunner());
        var changes = await service.GetCommitChangesAsync(_repositoryPath, commitSha, CancellationToken.None);

        Assert.Contains(changes, change => change.Kind == GitChangeKind.Added && change.Path == "added.txt");
        Assert.Contains(changes, change => change.Kind == GitChangeKind.Modified && change.Path == "modified.txt");
        Assert.Contains(changes, change => change.Kind == GitChangeKind.Deleted && change.Path == "deleted.txt");
        Assert.Contains(changes, change => change.Kind == GitChangeKind.Renamed && change.Path == "new-name.txt" && change.OriginalPath == "old-name.txt");
        var renamed = Assert.Single(changes, change => change.Kind == GitChangeKind.Renamed);
        var renamedDiff = await service.GetCommitChangeDiffAsync(_repositoryPath, commitSha, renamed, CancellationToken.None);
        Assert.Contains("rename from old-name.txt", renamedDiff);
        Assert.Contains("rename to new-name.txt", renamedDiff);
        Assert.DoesNotContain("deleted.txt", renamedDiff);
        var deleted = Assert.Single(changes, change => change.Kind == GitChangeKind.Deleted);
        var deletedDiff = await service.GetCommitChangeDiffAsync(_repositoryPath, commitSha, deleted, CancellationToken.None);
        Assert.Contains("deleted file mode", deletedDiff);
        Assert.Contains("-delete me", deletedDiff);

    }

    [Fact]
    public async Task GetTreeEntriesAsync_ReadsExactCommitAndIncludesDirectoriesAndLiteralPaths()
    {
        Directory.CreateDirectory(_repositoryPath);
        RunGit("init");
        RunGit("config", "user.name", "Tree Tester");
        RunGit("config", "user.email", "tree@example.test");
        Directory.CreateDirectory(Path.Combine(_repositoryPath, "folder"));
        File.WriteAllText(Path.Combine(_repositoryPath, "folder", "space name.txt"), "file");
        File.WriteAllText(Path.Combine(_repositoryPath, "old.txt"), "old");
        RunGit("add", ".");
        RunGit("commit", "-m", "baseline");
        var before = RunGit("rev-parse", "HEAD").Trim();
        File.Delete(Path.Combine(_repositoryPath, "old.txt"));
        RunGit("add", "-A");
        RunGit("commit", "-m", "delete");
        var service = new GitRepositoryService(new GitProcessRunner());
        var past = await service.GetTreeEntriesAsync(_repositoryPath, before, CancellationToken.None);
        var current = await service.GetTreeEntriesAsync(_repositoryPath, "HEAD", CancellationToken.None);
        Assert.Contains(past, entry => entry.Path == "old.txt" && entry.IsRegularFile);
        Assert.DoesNotContain(current, entry => entry.Path == "old.txt");
        Assert.Contains(current, entry => entry.Path == "folder" && !entry.IsRegularFile && entry.ObjectType == "tree");
        Assert.Contains(current, entry => entry.Path == "folder/space name.txt" && entry.IsRegularFile);
    }

    [Fact]
    public async Task MergeCommitDetailsCompareFirstParentOnly()
    {
        Directory.CreateDirectory(_repositoryPath);
        RunGit("init", "-b", "main");
        RunGit("config", "user.name", "Merge Tester");
        RunGit("config", "user.email", "merge@example.test");
        File.WriteAllText(Path.Combine(_repositoryPath, "base.txt"), "base");
        RunGit("add", ".");
        RunGit("commit", "-m", "baseline");
        RunGit("switch", "-c", "topic");
        File.WriteAllText(Path.Combine(_repositoryPath, "feature.txt"), "feature");
        RunGit("add", ".");
        RunGit("commit", "-m", "feature");
        RunGit("switch", "main");
        File.WriteAllText(Path.Combine(_repositoryPath, "main.txt"), "main");
        RunGit("add", ".");
        RunGit("commit", "-m", "main");
        RunGit("merge", "--no-ff", "-m", "merge", "topic");
        var git = new GitRepositoryService(new GitProcessRunner());
        var files = await git.GetCommitChangesAsync(_repositoryPath, "HEAD", CancellationToken.None);
        Assert.Equal("feature.txt", Assert.Single(files).Path);
        Assert.Contains("+feature", await git.GetCommitFileDiffAsync(_repositoryPath, "HEAD", "feature.txt", CancellationToken.None));
    }

    [Fact]
    public async Task GetCommitFileDiffAsync_ReturnsOnlyRequestedCommitFile()
    {
        Directory.CreateDirectory(_repositoryPath);
        RunGit("init");
        RunGit("config", "user.name", "Commit Detail Tester");
        RunGit("config", "user.email", "details@example.test");
        File.WriteAllText(Path.Combine(_repositoryPath, "safe.txt"), "before\n");
        RunGit("add", ".");
        RunGit("commit", "-m", "baseline");
        File.WriteAllText(Path.Combine(_repositoryPath, "safe.txt"), "after\n");
        RunGit("add", ".");
        RunGit("commit", "-m", "change safe file");
        var commitSha = RunGit("rev-parse", "HEAD").Trim();

        var service = new GitRepositoryService(new GitProcessRunner());
        var diff = await service.GetCommitFileDiffAsync(_repositoryPath, commitSha, "safe.txt", CancellationToken.None);

        Assert.Contains("diff --git a/safe.txt b/safe.txt", diff);
        Assert.Contains("+after", diff);
        await Assert.ThrowsAsync<ArgumentException>(() => service.GetCommitFileDiffAsync(_repositoryPath, commitSha, "../outside.txt", CancellationToken.None));
        await Assert.ThrowsAsync<InvalidOperationException>(() => service.GetCommitChangesAsync(_repositoryPath, "--help", CancellationToken.None));
    }

    [Fact]
    public async Task SelectedHeadFileVerificationRejectsStagedUnstagedAndAssumeUnchangedEditsButIgnoresOthers()
    {
        Directory.CreateDirectory(_repositoryPath);
        RunGit("init");
        RunGit("config", "user.name", "Selected Reviewer");
        RunGit("config", "user.email", "selected@example.test");
        File.WriteAllText(Path.Combine(_repositoryPath, "selected.txt"), "committed\n");
        File.WriteAllText(Path.Combine(_repositoryPath, "unrelated.txt"), "other\n");
        RunGit("add", "."); RunGit("commit", "-m", "baseline");
        var head = RunGit("rev-parse", "HEAD").Trim();
        var service = new GitRepositoryService(new GitProcessRunner());
        var token = TestContext.Current.CancellationToken;
        File.WriteAllText(Path.Combine(_repositoryPath, "unrelated.txt"), "changed unrelated\n");
        Assert.True(await service.IsSelectedHeadFileCleanAsync(_repositoryPath, head, "selected.txt", token));
        RunGit("add", "unrelated.txt");
        Assert.True(await service.IsSelectedHeadFileCleanAsync(_repositoryPath, head, "selected.txt", token));
        File.WriteAllText(Path.Combine(_repositoryPath, "selected.txt"), "local edit\n");
        Assert.False(await service.IsSelectedHeadFileCleanAsync(_repositoryPath, head, "selected.txt", token));
        RunGit("add", "selected.txt");
        File.WriteAllText(Path.Combine(_repositoryPath, "selected.txt"), "committed\n");
        Assert.False(await service.IsSelectedHeadFileCleanAsync(_repositoryPath, head, "selected.txt", token));
        RunGit("add", "selected.txt"); // index now matches the committed bytes
        Assert.True(await service.IsSelectedHeadFileCleanAsync(_repositoryPath, head, "selected.txt", token));
        RunGit("update-index", "--assume-unchanged", "selected.txt");
        File.WriteAllText(Path.Combine(_repositoryPath, "selected.txt"), "hidden local edit\n");
        Assert.False(await service.IsSelectedHeadFileCleanAsync(_repositoryPath, head, "selected.txt", token));
        RunGit("update-index", "--no-assume-unchanged", "selected.txt");
        File.Delete(Path.Combine(_repositoryPath, "selected.txt"));
        Assert.False(await service.IsSelectedHeadFileCleanAsync(_repositoryPath, head, "selected.txt", token));
    }

    [Fact]
    public async Task SelectedHeadVerificationHonorsCleanCrLfCheckoutAndTextAttributes()
    {
        Directory.CreateDirectory(_repositoryPath);
        RunGit("init");
        RunGit("config", "user.name", "CRLF Reviewer");
        RunGit("config", "user.email", "crlf@example.test");
        RunGit("config", "core.autocrlf", "true");
        File.WriteAllText(Path.Combine(_repositoryPath, ".gitattributes"), "*.txt text eol=crlf\n");
        var selected = Path.Combine(_repositoryPath, "selected.txt");
        File.WriteAllText(selected, "first\r\nsecond\r\n");
        RunGit("add", "."); RunGit("commit", "-m", "CRLF baseline");
        var head = RunGit("rev-parse", "HEAD").Trim();
        Assert.Contains("\r\n", File.ReadAllText(selected));
        var service = new GitRepositoryService(new GitProcessRunner());
        Assert.True(await service.IsSelectedHeadFileCleanAsync(_repositoryPath, head, "selected.txt", TestContext.Current.CancellationToken));
        File.WriteAllText(selected, "first\r\nchanged\r\n");
        Assert.False(await service.IsSelectedHeadFileCleanAsync(_repositoryPath, head, "selected.txt", TestContext.Current.CancellationToken));
    }

    private string RunGit(params string[] arguments)
    {
        using var process = new Process
        {
            StartInfo = new ProcessStartInfo
            {
                FileName = "git",
                WorkingDirectory = _repositoryPath,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false,
                CreateNoWindow = true
            }
        };
        foreach (var argument in arguments) process.StartInfo.ArgumentList.Add(argument);
        process.Start();
        var output = process.StandardOutput.ReadToEnd();
        var error = process.StandardError.ReadToEnd();
        process.WaitForExit();
        if (process.ExitCode != 0) throw new InvalidOperationException($"git {string.Join(' ', arguments)} failed: {error}");
        return output;
    }

    public void Dispose()
    {
        if (!Directory.Exists(_repositoryPath)) return;

        // Cleanup is best-effort. These tests assert Git behavior, not Windows' timing for
        // releasing transient file handles. A locked temp repository must not turn a passed
        // product assertion into a failed test run.
        for (var attempt = 1; attempt <= 5; attempt++)
        {
            try
            {
                Directory.Delete(_repositoryPath, recursive: true);
                return;
            }
            catch (UnauthorizedAccessException)
            {
                if (attempt < 5) Thread.Sleep(100 * attempt);
            }
            catch (IOException)
            {
                if (attempt < 5) Thread.Sleep(100 * attempt);
            }
        }
    }
}

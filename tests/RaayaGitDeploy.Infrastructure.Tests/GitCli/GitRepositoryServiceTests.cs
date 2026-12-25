using RaayaGitDeploy.Core.Git;
using RaayaGitDeploy.Infrastructure.GitCli;

namespace RaayaGitDeploy.Infrastructure.Tests.GitCli;

public sealed class GitRepositoryServiceTests
{
    [Fact]
    public async Task GetContextAsync_ReturnsRootBranchAndHead()
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        var root = Path.Combine(Path.GetTempPath(), $"rgd-{Guid.NewGuid():N}");
        Directory.CreateDirectory(root);

        try
        {
            var runner = new GitProcessRunner();
            await runner.RunAsync(root, new[] { "init", "-b", "main" }, cancellationToken);
            await runner.RunAsync(root, new[] { "config", "user.email", "test@example.invalid" }, cancellationToken);
            await runner.RunAsync(root, new[] { "config", "user.name", "Raaya Test" }, cancellationToken);

            await File.WriteAllTextAsync(
                Path.Combine(root, "README.md"),
                "# test",
                cancellationToken);
            await runner.RunAsync(root, new[] { "add", "README.md" }, cancellationToken);
            await runner.RunAsync(root, new[] { "commit", "-m", "initial" }, cancellationToken);

            var service = new GitRepositoryService(runner);

            var context = await service.GetContextAsync(root, cancellationToken);

            Assert.Equal(
                Path.GetFullPath(root).TrimEnd(Path.DirectorySeparatorChar),
                context.RootPath.TrimEnd(Path.DirectorySeparatorChar));
            Assert.Equal("main", context.BranchName);
            Assert.Matches("^[0-9a-f]{40}$", context.HeadSha);
        }
        finally
        {
            DeleteDirectory(root);
        }
    }

    [Fact]
    public async Task GetChangesSinceAsync_AndGetDiffAsync_CompareCommittedChanges()
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        var root = Path.Combine(Path.GetTempPath(), $"rgd-{Guid.NewGuid():N}");
        Directory.CreateDirectory(root);
        Directory.CreateDirectory(Path.Combine(root, "src"));

        try
        {
            var runner = new GitProcessRunner();
            await runner.RunAsync(root, new[] { "init", "-b", "main" }, cancellationToken);
            await runner.RunAsync(root, new[] { "config", "user.email", "test@example.invalid" }, cancellationToken);
            await runner.RunAsync(root, new[] { "config", "user.name", "Raaya Test" }, cancellationToken);

            await File.WriteAllTextAsync(
                Path.Combine(root, "src", "app.cs"),
                "before\n",
                cancellationToken);
            await File.WriteAllTextAsync(
                Path.Combine(root, "src", "old-name.cs"),
                "rename me\n",
                cancellationToken);
            await runner.RunAsync(root, new[] { "add", "." }, cancellationToken);
            await runner.RunAsync(root, new[] { "commit", "-m", "baseline" }, cancellationToken);

            await File.WriteAllTextAsync(
                Path.Combine(root, "src", "app.cs"),
                "after\n",
                cancellationToken);
            await runner.RunAsync(
                root,
                new[] { "mv", "src/old-name.cs", "src/new-name.cs" },
                cancellationToken);
            await runner.RunAsync(root, new[] { "add", "." }, cancellationToken);
            await runner.RunAsync(root, new[] { "commit", "-m", "second" }, cancellationToken);

            var service = new GitRepositoryService(runner);

            var changes = await service.GetChangesSinceAsync(
                root,
                new GitComparisonRequest("HEAD~1"),
                cancellationToken);
            var diff = await service.GetDiffAsync(
                root,
                "src/app.cs",
                "HEAD~1",
                cancellationToken);

            Assert.Contains(changes, change =>
                change.Path == "src/app.cs" && change.Kind == GitChangeKind.Modified);
            Assert.Contains(changes, change =>
                change.Path == "src/new-name.cs" &&
                change.OriginalPath == "src/old-name.cs" &&
                change.Kind == GitChangeKind.Renamed);
            Assert.Contains("-before", diff, StringComparison.Ordinal);
            Assert.Contains("+after", diff, StringComparison.Ordinal);
        }
        finally
        {
            DeleteDirectory(root);
        }
    }

    [Fact]
    public async Task GetDiffAsync_UntrackedTextFile_ReturnsAllAddedPreview()
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        var root = Path.Combine(Path.GetTempPath(), $"rgd-{Guid.NewGuid():N}");
        Directory.CreateDirectory(root);

        try
        {
            var runner = new GitProcessRunner();
            await runner.RunAsync(root, new[] { "init", "-b", "main" }, cancellationToken);
            await runner.RunAsync(root, new[] { "config", "user.email", "test@example.invalid" }, cancellationToken);
            await runner.RunAsync(root, new[] { "config", "user.name", "Raaya Test" }, cancellationToken);

            await File.WriteAllTextAsync(Path.Combine(root, "README.md"), "# test\n", cancellationToken);
            await runner.RunAsync(root, new[] { "add", "README.md" }, cancellationToken);
            await runner.RunAsync(root, new[] { "commit", "-m", "baseline" }, cancellationToken);

            const string relativePath = "notes new.txt";
            await File.WriteAllTextAsync(
                Path.Combine(root, relativePath),
                "first line\nsecond line\n",
                cancellationToken);

            var service = new GitRepositoryService(runner);

            var diff = await service.GetDiffAsync(root, relativePath, null, cancellationToken);

            Assert.Contains("--- /dev/null", diff, StringComparison.Ordinal);
            Assert.Contains("+++ b/notes new.txt", diff, StringComparison.Ordinal);
            Assert.Contains("+first line", diff, StringComparison.Ordinal);
            Assert.Contains("+second line", diff, StringComparison.Ordinal);
        }
        finally
        {
            DeleteDirectory(root);
        }
    }

    [Fact]
    public async Task GetDiffAsync_UntrackedBinaryFile_DoesNotRenderTextPreview()
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        var root = Path.Combine(Path.GetTempPath(), $"rgd-{Guid.NewGuid():N}");
        Directory.CreateDirectory(root);

        try
        {
            var runner = new GitProcessRunner();
            await runner.RunAsync(root, new[] { "init", "-b", "main" }, cancellationToken);
            await runner.RunAsync(root, new[] { "config", "user.email", "test@example.invalid" }, cancellationToken);
            await runner.RunAsync(root, new[] { "config", "user.name", "Raaya Test" }, cancellationToken);

            await File.WriteAllTextAsync(Path.Combine(root, "README.md"), "# test\n", cancellationToken);
            await runner.RunAsync(root, new[] { "add", "README.md" }, cancellationToken);
            await runner.RunAsync(root, new[] { "commit", "-m", "baseline" }, cancellationToken);

            const string relativePath = "asset.bin";
            await File.WriteAllBytesAsync(
                Path.Combine(root, relativePath),
                [0x52, 0x47, 0x44, 0x00, 0x01, 0x02, 0xFF],
                cancellationToken);

            var service = new GitRepositoryService(runner);

            var diff = await service.GetDiffAsync(root, relativePath, null, cancellationToken);

            Assert.Equal(string.Empty, diff);
        }
        finally
        {
            DeleteDirectory(root);
        }
    }

    [Fact]
    public async Task GetDiffAsync_UntrackedTextFileAbovePreviewLimit_ReturnsEmpty()
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        var root = Path.Combine(Path.GetTempPath(), $"rgd-{Guid.NewGuid():N}");
        Directory.CreateDirectory(root);

        try
        {
            var runner = new GitProcessRunner();
            await runner.RunAsync(root, new[] { "init", "-b", "main" }, cancellationToken);
            await runner.RunAsync(root, new[] { "config", "user.email", "test@example.invalid" }, cancellationToken);
            await runner.RunAsync(root, new[] { "config", "user.name", "Raaya Test" }, cancellationToken);

            await File.WriteAllTextAsync(Path.Combine(root, "README.md"), "# test\n", cancellationToken);
            await runner.RunAsync(root, new[] { "add", "README.md" }, cancellationToken);
            await runner.RunAsync(root, new[] { "commit", "-m", "baseline" }, cancellationToken);

            const string relativePath = "large-notes.txt";
            await File.WriteAllTextAsync(
                Path.Combine(root, relativePath),
                "0123456789abcdef\nsecond line\n",
                cancellationToken);

            var service = new GitRepositoryService(runner);

            var diff = await service.GetDiffAsync(
                root,
                relativePath,
                null,
                maxUntrackedPreviewBytes: 16,
                cancellationToken);

            Assert.Equal(string.Empty, diff);
        }
        finally
        {
            DeleteDirectory(root);
        }
    }

    [Fact]
    public async Task GetCommitFilePreviewAsync_ReadsPinnedTextAndPriorDeletedVersionWithoutChangingWorkingTree()
    {
        var token = TestContext.Current.CancellationToken;
        var root = Path.Combine(Path.GetTempPath(), $"rgd-{Guid.NewGuid():N}");
        Directory.CreateDirectory(root);
        try
        {
            var runner = new GitProcessRunner();
            await runner.RunAsync(root, ["init", "-b", "main"], token);
            await runner.RunAsync(root, ["config", "user.email", "test@example.invalid"], token);
            await runner.RunAsync(root, ["config", "user.name", "Raaya Test"], token);
            await runner.RunAsync(root, ["config", "core.autocrlf", "false"], token);
            const string textPath = "notes [draft].txt";
            await File.WriteAllTextAsync(Path.Combine(root, textPath), "committed first\n", token);
            await File.WriteAllTextAsync(Path.Combine(root, "deleted.txt"), "old content\n", token);
            await File.WriteAllTextAsync(Path.Combine(root, "old.txt"), "renamed content\n", token);
            await File.WriteAllBytesAsync(Path.Combine(root, "binary.bin"), [0x00, 0xFF, 0x01], token);
            await File.WriteAllTextAsync(Path.Combine(root, "large.txt"), new string('x', 256), token);
            await File.WriteAllTextAsync(Path.Combine(root, "empty.txt"), "", token);
            await runner.RunAsync(root, ["add", "."], token);
            await runner.RunAsync(root, ["commit", "-m", "initial"], token);
            var service = new GitRepositoryService(runner);
            var first = (await service.GetContextAsync(root, token)).HeadSha;

            await File.WriteAllTextAsync(Path.Combine(root, textPath), "committed second\n", token);
            await runner.RunAsync(root, ["rm", "deleted.txt"], token);
            await runner.RunAsync(root, ["mv", "old.txt", "new.txt"], token);
            await runner.RunAsync(root, ["add", "."], token);
            await runner.RunAsync(root, ["commit", "-m", "second"], token);
            var second = (await service.GetContextAsync(root, token)).HeadSha;
            await File.WriteAllTextAsync(Path.Combine(root, textPath), "uncommitted local text\n", token);

            var historical = await service.GetCommitFilePreviewAsync(root, first, new GitChange(textPath, GitChangeKind.Added), 128, token);
            Assert.Equal(first, historical.CommitSha);
            Assert.Equal("committed first\n", historical.Text);
            Assert.Null(historical.UnavailableReason);
            var deleted = await service.GetCommitFilePreviewAsync(root, second, new GitChange("deleted.txt", GitChangeKind.Deleted), 128, token);
            Assert.Equal(first, deleted.CommitSha);
            Assert.Equal("old content\n", deleted.Text);
            var renamed = await service.GetCommitFilePreviewAsync(root, second, new GitChange("new.txt", GitChangeKind.Renamed, "old.txt"), 128, token);
            Assert.Equal("renamed content\n", renamed.Text);
            var binary = await service.GetCommitFilePreviewAsync(root, first, new GitChange("binary.bin", GitChangeKind.Added), 128, token);
            Assert.Null(binary.Text);
            Assert.Contains("binary", binary.UnavailableReason!, StringComparison.OrdinalIgnoreCase);
            var large = await service.GetCommitFilePreviewAsync(root, first, new GitChange("large.txt", GitChangeKind.Added), 128, token);
            Assert.Null(large.Text);
            Assert.Contains("limit", large.UnavailableReason!, StringComparison.OrdinalIgnoreCase);
            var empty = await service.GetCommitFilePreviewAsync(root, first, new GitChange("empty.txt", GitChangeKind.Added), 128, token);
            Assert.Equal(string.Empty, empty.Text);
            var absent = await service.GetCommitFilePreviewAsync(root, first, new GitChange("not-there.txt", GitChangeKind.Added), 128, token);
            Assert.Null(absent.Text);
            Assert.NotNull(absent.UnavailableReason);
            await Assert.ThrowsAsync<ArgumentException>(() => service.GetCommitFilePreviewAsync(root, "HEAD", new GitChange(textPath, GitChangeKind.Added), 128, token));
            Assert.Equal("uncommitted local text\n", await File.ReadAllTextAsync(Path.Combine(root, textPath), token));
            Assert.Equal(second, (await service.GetContextAsync(root, token)).HeadSha);
        }
        finally
        {
            DeleteDirectory(root);
        }
    }

    private static void DeleteDirectory(string path)
    {
        if (!Directory.Exists(path))
        {
            return;
        }

        foreach (var file in Directory.EnumerateFiles(path, "*", SearchOption.AllDirectories))
        {
            File.SetAttributes(file, FileAttributes.Normal);
        }

        foreach (var directory in Directory
                     .EnumerateDirectories(path, "*", SearchOption.AllDirectories)
                     .OrderByDescending(static directory => directory.Length))
        {
            File.SetAttributes(directory, FileAttributes.Normal);
        }

        File.SetAttributes(path, FileAttributes.Normal);
        Directory.Delete(path, recursive: true);
    }
}

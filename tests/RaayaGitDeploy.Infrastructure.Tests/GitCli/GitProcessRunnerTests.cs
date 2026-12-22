using RaayaGitDeploy.Infrastructure.GitCli;

namespace RaayaGitDeploy.Infrastructure.Tests.GitCli;

public sealed class GitProcessRunnerTests
{
    [Fact]
    public async Task RunAsync_GitVersion_ReturnsSuccessfulResult()
    {
        var runner = new GitProcessRunner();

        var result = await runner.RunAsync(
            Directory.GetCurrentDirectory(),
            new[] { "--version" },
            CancellationToken.None);

        Assert.Equal(0, result.ExitCode);
        Assert.StartsWith("git version ", result.StandardOutput.Trim());
        Assert.True(string.IsNullOrWhiteSpace(result.StandardError));
    }
    [Fact]
    public async Task RunAsync_PreservesPersianCommitMetadataAndDiff()
    {
        var root = Path.Combine(Path.GetTempPath(), "raaya-utf8-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        var runner = new GitProcessRunner();
        async Task<string> Git(params string[] args)
        {
            var result = await runner.RunAsync(root, args, CancellationToken.None);
            Assert.True(result.ExitCode == 0, result.StandardError);
            return result.StandardOutput;
        }

        try
        {
            await Git("init");
            await Git("config", "user.name", "نویسنده فارسی");
            await Git("config", "user.email", "test@example.invalid");
            await Git("config", "commit.gpgsign", "false");
            await Git("config", "i18n.commitEncoding", "UTF-8");
            await Git("config", "i18n.logOutputEncoding", "ISO-8859-1");
            await File.WriteAllTextAsync(Path.Combine(root, "متن.txt"), "نمایش صحیح فارسی\n", new System.Text.UTF8Encoding(false), TestContext.Current.CancellationToken);
            await Git("add", "--", "متن.txt");
            await Git("commit", "-m", "اصلاح نمایش متن");
            var log = await Git("log", "-1", "--format=%an%n%s");
            Assert.Contains("نویسنده فارسی", log);
            Assert.Contains("اصلاح نمایش متن", log);
            var diff = await Git("show", "--format=", "--no-color", "HEAD");
            Assert.Contains("متن.txt", diff);
            Assert.Contains("نمایش صحیح فارسی", diff);
        }
        finally
        {
            foreach (var file in Directory.EnumerateFiles(root, "*", SearchOption.AllDirectories)) File.SetAttributes(file, FileAttributes.Normal);
            foreach (var directory in Directory.EnumerateDirectories(root, "*", SearchOption.AllDirectories).OrderByDescending(path => path.Length)) File.SetAttributes(directory, FileAttributes.Normal);
            Directory.Delete(root, recursive: true);
        }
    }
}

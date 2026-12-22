using RaayaGitDeploy.Presentation.Workspace;

namespace RaayaGitDeploy.Presentation.Tests.Workspace;

public sealed class ProjectFileBrowserTests
{
    [Fact]
    public void EnumeratesOnlyExpandedFoldersIncludingHiddenAndGeneratedFilesAndPreservesSelection()
    {
        var root = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            foreach (var path in new[] { ".git/config", ".gitignore", ".htaccess", ".env", "web/dist/index.js", "web/node_modules/deep/file.js", "api/file.php" })
            {
                var full = Path.Combine(root, path);
                Directory.CreateDirectory(Path.GetDirectoryName(full)!);
                File.WriteAllText(full, path);
            }

            var browser = new ProjectFileBrowser(root);
            Assert.Contains(browser.Rows, row => row.RelativePath == ".htaccess");
            Assert.Contains(browser.Rows, row => row.RelativePath == ".env" && row.IsSensitive);
            Assert.DoesNotContain(browser.Rows, row => row.RelativePath.StartsWith(".git/") || row.RelativePath == ".git");
            Assert.DoesNotContain(browser.Rows, row => row.RelativePath.Contains('/'));
            browser.SetSelected(browser.Rows.Single(row => row.RelativePath == ".htaccess"), true);
            browser.Toggle(browser.Rows.Single(row => row.RelativePath == "web"));
            Assert.Contains(browser.Rows, row => row.RelativePath == "web/dist");
            Assert.DoesNotContain(browser.Rows, row => row.RelativePath == "web/dist/index.js");
            browser.Toggle(browser.Rows.Single(row => row.RelativePath == "web/dist"));
            var output = browser.Rows.Single(row => row.RelativePath == "web/dist/index.js");
            browser.SetSelected(output, true);
            browser.Toggle(browser.Rows.Single(row => row.RelativePath == "web"));
            Assert.DoesNotContain(browser.Rows, row => row.RelativePath == output.RelativePath);
            Assert.Equal(2, browser.Selected.Count);
            Assert.Contains(output.RelativePath, browser.Selected);
            browser.Toggle(browser.Rows.Single(row => row.RelativePath == "api"));
            browser.SetSelected(browser.Rows.Single(row => row.RelativePath == "api/file.php"), true);
            Assert.Equal(3, browser.Selected.Count);
            browser.ClearSelection();
            Assert.Empty(browser.Selected);
            Assert.Throws<InvalidOperationException>(() => ProjectFileBrowser.ValidateFile(root, ".git/config"));
            Assert.Throws<InvalidOperationException>(() => ProjectFileBrowser.ValidateFile(root, "web/dist"));
            Assert.Throws<InvalidOperationException>(() => ProjectFileBrowser.ValidateFile(root, "../escape"));
        }
        finally { Directory.Delete(root, true); }
    }

    [Fact]
    public void RejectsLinkedDirectoriesAndFilesWithoutTraversingOutsideRepository()
    {
        var root = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N"));
        var outside = root + "-outside";
        Directory.CreateDirectory(root); Directory.CreateDirectory(outside);
        try
        {
            File.WriteAllText(Path.Combine(outside, "secret.txt"), "not inside");
            try { Directory.CreateSymbolicLink(Path.Combine(root, "link"), outside); }
            catch (Exception ex) when (ex is UnauthorizedAccessException or IOException or PlatformNotSupportedException) { return; }
            var browser = new ProjectFileBrowser(root);
            Assert.DoesNotContain(browser.Rows, row => row.RelativePath == "link");
            Assert.Throws<InvalidOperationException>(() => ProjectFileBrowser.ValidateFile(root, "link/secret.txt"));
        }
        finally { Directory.Delete(root, true); Directory.Delete(outside, true); }
    }
}

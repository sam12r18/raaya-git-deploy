using RaayaGitDeploy.Presentation.Workspace;

namespace RaayaGitDeploy.Presentation.Tests.Workspace;

public sealed class ProjectFileBrowserTests
{
    [Fact]
    public void File_rows_include_local_modified_time_and_format_icon()
    {
        var root=Path.Combine(Path.GetTempPath(),Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            var path=Path.Combine(root,"index.html");
            File.WriteAllText(path,"<html></html>");
            var date=new DateTime(2026,1,2,14,30,0,DateTimeKind.Local);
            File.SetLastWriteTime(path,date);
            var browser=new ProjectFileBrowser(root);
            var row=Assert.Single(browser.Rows);
            Assert.Equal("HTML",row.FormatIconLabel);
            Assert.Equal(File.GetLastWriteTime(path),row.LastModifiedLocal);
            Assert.Equal("2026-01-02 14:30",row.ModifiedLabel);
        }
        finally{Directory.Delete(root,true);}
    }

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
    public void SelectingCollapsedFolderIncludesAllEligibleNestedFilesAndShowsPartialState()
    {
        var root = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            foreach (var path in new[] { "web/dist/index.js", "web/dist/.htaccess", "web/dist/assets/app.js", "web/dist/.git/config", "api/keep.php" })
            {
                var full = Path.Combine(root, path);
                Directory.CreateDirectory(Path.GetDirectoryName(full)!);
                File.WriteAllText(full, path);
            }
            var browser = new ProjectFileBrowser(root);
            browser.Toggle(browser.Rows.Single(row => row.RelativePath == "web"));
            var dist = browser.Rows.Single(row => row.RelativePath == "web/dist");
            var files = browser.EnumerateFolderSelection(dist, TestContext.Current.CancellationToken);
            Assert.Equal(3, files.Count);
            Assert.Empty(browser.Selected);
            browser.SelectFolder(dist, files);
            Assert.True(browser.SelectionState(dist));
            Assert.DoesNotContain(browser.Rows, row => row.RelativePath == "web/dist/index.js");
            browser.Toggle(dist);
            var nested = browser.Rows.Single(row => row.RelativePath == "web/dist/assets");
            Assert.True(browser.SelectionState(nested));
            var hidden = browser.Rows.Single(row => row.RelativePath == "web/dist/.htaccess");
            Assert.True(hidden.IsChecked);
            browser.SetSelected(hidden, false);
            Assert.Null(browser.SelectionState(dist));
            browser.SelectFolder(dist, files);
            Assert.True(browser.SelectionState(dist));
            browser.DeselectFolder(nested);
            Assert.Null(browser.SelectionState(dist));
            Assert.False(browser.SelectionState(nested));
            browser.DeselectFolder(dist);
            Assert.Empty(browser.Selected);
            Assert.False(browser.SelectionState(dist));
            using var cancel = new CancellationTokenSource();
            cancel.Cancel();
            Assert.Throws<OperationCanceledException>(() => browser.EnumerateFolderSelection(dist, cancel.Token));
            Assert.Empty(browser.Selected);
        }
        finally { Directory.Delete(root, true); }
    }

    [Fact]
    public void FolderStateTracksIndividualSelectionsAndChangedDirectoryContents()
    {
        var root = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N"));
        var folder = Path.Combine(root, "dist");
        Directory.CreateDirectory(folder);
        try
        {
            File.WriteAllText(Path.Combine(folder, "first.js"), "first");
            File.WriteAllText(Path.Combine(folder, "second.js"), "second");
            var browser = new ProjectFileBrowser(root);
            var dist = browser.Rows.Single(row => row.RelativePath == "dist");
            browser.Toggle(dist);
            foreach (var child in browser.Rows.Where(row => !row.IsFolder)) browser.SetSelected(child, true);
            Assert.True(browser.SelectionState(dist));
            browser.Toggle(dist);
            File.Delete(Path.Combine(folder, "first.js"));
            File.WriteAllText(Path.Combine(folder, "third.js"), "third");
            browser.Toggle(dist);
            Assert.Equal(1, browser.LastInvalidatedSelectionCount);
            Assert.DoesNotContain("dist/first.js", browser.Selected);
            Assert.Null(browser.SelectionState(dist));
            browser.SetSelected(browser.Rows.Single(row => row.RelativePath == "dist/third.js"), true);
            Assert.True(browser.SelectionState(dist));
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

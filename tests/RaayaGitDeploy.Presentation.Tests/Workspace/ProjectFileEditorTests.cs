using RaayaGitDeploy.Presentation.Workspace;

namespace RaayaGitDeploy.Presentation.Tests.Workspace;

public sealed class ProjectFileEditorTests
{
    [Theory]
    [InlineData("controller.php", "PHP")]
    [InlineData("index.html", "HTML")]
    [InlineData("app.CSS", "CSS")]
    [InlineData("main.java", "JAVA")]
    [InlineData("window.cs", "C#")]
    [InlineData("unknown", "")]
    public void RowsExposeCompactTypeAndIndent(string name, string expected)
    {
        ProjectFileRow row = new("src/" + name, name, 1, false, false, false);
        Assert.Equal(expected, row.TypeBadge);
        Assert.Equal(14d, row.Indent);
        Assert.True(row.IsFile);
        Assert.Equal(0d, row.ExpandOpacity);
        Assert.Equal(1d, row.EditorOpacity);
        var folder = new ProjectFileRow("src", "src", 0, true, true, false);
        Assert.Equal("", folder.TypeBadge);
        Assert.Equal(0d, folder.Indent);
        Assert.Equal(1d, folder.ExpandOpacity);
        Assert.Equal(0d, folder.EditorOpacity);
        Assert.NotEqual(folder.IconGlyph, row.IconGlyph);
    }

    [Fact]
    public void EditorUsesOneAbsoluteFileArgumentAndNeverShellExecutesSource()
    {
        var temp = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N"));
        var root = Path.Combine(temp, "project");
        Directory.CreateDirectory(root);
        try
        {
            var code = Path.Combine(temp, "Code.exe");
            File.WriteAllText(code, "not executed");
            var name = "test & example.php";
            var file = Path.Combine(root, name);
            File.WriteAllText(file, "<?php // fixture");
            var browser = new ProjectFileBrowser(root);
            var row = browser.Rows.Single();
            var info = ProjectFileEditor.Prepare(root, row, new("VS Code", code));
            Assert.False(info.UseShellExecute);
            Assert.Equal(code, info.FileName);
            Assert.Equal(new[]{file}, info.ArgumentList);
            Assert.Equal(temp, info.WorkingDirectory);
            Assert.Empty(browser.Selected);
            Assert.Equal("<?php // fixture", File.ReadAllText(file));
            Assert.Throws<InvalidOperationException>(() => ProjectFileEditor.Prepare(root, row with { RelativePath = "../Code.exe" }, new("VS Code", code)));
            Assert.Throws<InvalidOperationException>(() => ProjectFileEditor.Prepare(root, row with { IsFolder = true }, new("VS Code", code)));
            Assert.Throws<InvalidOperationException>(() => ProjectFileEditor.Prepare(root, row, new("Missing", Path.Combine(temp, "missing.exe"))));
        }
        finally { Directory.Delete(temp, true); }
    }

    [Fact]
    public void EditorCannotOpenGitMetadataOrReplacedLink()
    {
        var temp = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N"));
        var root=Path.Combine(temp,"project");
        Directory.CreateDirectory(Path.Combine(root,".git"));
        try
        {
            var code=Path.Combine(temp,"Code.exe");
            File.WriteAllText(code,"fixture");
            var editor=new ProjectCodeEditor("fixture",code);
            File.WriteAllText(Path.Combine(root,".git","config"),"fixture");
            Assert.Throws<InvalidOperationException>(() => ProjectFileEditor.Prepare(root,new(".git/config","config",1,false,false,false),editor));
            var file=Path.Combine(root,"source.php");
            File.WriteAllText(file,"fixture");
            var browser=new ProjectFileBrowser(root);
            var row=browser.Rows.Single();
            File.Delete(file);
            try { File.CreateSymbolicLink(file,code); }
            catch(Exception e) when(e is IOException or UnauthorizedAccessException or PlatformNotSupportedException) { return; }
            Assert.Throws<InvalidOperationException>(() => ProjectFileEditor.Prepare(root,row,editor));
        }
        finally { Directory.Delete(temp,true); }
    }
}

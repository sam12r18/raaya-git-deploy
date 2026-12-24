using RaayaGitDeploy.Android.Core.Direct;

namespace RaayaGitDeploy.Android.Core.Tests.Direct;

public class DirectFileTreeTests
{
    [Fact]
    public void Groups_nested_folders_and_preserves_exact_paths()
    {
        var roots=DirectFileTree.Build(["app/Http/a.php","app/Support/B.php","docs/x.md","root.txt"]);
        Assert.Equal(new[]{"app","docs","root.txt"},roots.Select(x=>x.Name));
        var app=roots[0];Assert.True(app.IsFolder);Assert.Equal(2,app.FileCount);
        Assert.Equal("app/Http/a.php",app.Children[0].Children[0].Path);
        Assert.False(roots[2].IsFolder);
    }
    [Fact]
    public void Keeps_case_distinct_and_deduplicates_only_exact_paths()
    {
        var roots=DirectFileTree.Build(["Public/a.php","public/a.php","Public/a.php"]);
        Assert.Equal(2,roots.Count);
        Assert.All(roots,x=>Assert.Equal(1,x.FileCount));
    }
}

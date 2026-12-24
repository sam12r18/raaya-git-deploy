using RaayaGitDeploy.Android.Core.Direct;
namespace RaayaGitDeploy.Android.Core.Tests.Direct;

public sealed class DirectFilePresentationTests
{
    [Theory]
    [InlineData("src/Foo.JAVA","JAVA")]
    [InlineData("app/view.blade.php","PHP")]
    [InlineData("public/index.html","HTML")]
    [InlineData("public/css/main.CSS","CSS")]
    [InlineData("src/App.tsx","TSX")]
    [InlineData("README.md","MD")]
    [InlineData("file.unknown","FILE")]
    [InlineData("no-extension","FILE")]
    public void File_type_badge_is_case_insensitive_and_based_on_last_extension(string path,string badge)
        => Assert.Equal(badge,DirectFilePresentation.Describe(path,"modified").TypeBadge);

    [Theory]
    [InlineData("added","جدید","#176D3E","#79E1A0")]
    [InlineData("modified","تغییرکرده","#175DA8","#90C5FF")]
    [InlineData("removed","حذف شده","#A33036","#FFABB0")]
    public void Change_has_text_and_distinct_contrast_colors(string change,string label,string light,string dark)
    {
        var item=DirectFilePresentation.Describe("index.php",change);
        Assert.Equal(label,item.ChangeLabel);
        Assert.Equal(light,item.LightChangeColor);
        Assert.Equal(dark,item.DarkChangeColor);
    }
}

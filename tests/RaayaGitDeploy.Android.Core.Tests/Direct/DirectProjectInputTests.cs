using RaayaGitDeploy.Android.Core.Direct;
namespace RaayaGitDeploy.Android.Core.Tests.Direct;
public sealed class DirectProjectInputTests
{
    [Theory]
    [InlineData("", "owner/repo", "main", "owner", "name")]
    [InlineData("Project", "https://github.com/owner/repo", "main", "owner", "repository")]
    [InlineData("Project", "owner/..", "main", "owner", "repository")]
    [InlineData("Project", "owner/repo", "", "owner", "branch")]
    [InlineData("Project", "owner/repo", "main", "", "githubUser")]
    public void Invalid_project_form_identifies_field(string name,string repository,string branch,string user,string field)
    {
        Assert.Equal(field,Assert.Throws<ArgumentException>(()=>DirectProject.Create(name,repository,branch,"target",user)).ParamName);
    }
    [Fact]
    public void Valid_project_keeps_existing_normalization()
    {
        var p=DirectProject.Create(" بهار ادب "," owner/repo "," main ","target"," owner ");
        Assert.Equal("بهار ادب",p.Name);Assert.Equal("owner/repo",p.Repository);Assert.Equal("main",p.Branch);Assert.Equal("owner",p.GitHubUser);
    }
}

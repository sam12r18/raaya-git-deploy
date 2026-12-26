using RaayaGitDeploy.Android.Core.Direct;
using RaayaGitDeploy.Core.Deployment;

namespace RaayaGitDeploy.Android.Core.Tests.Direct;

public sealed class DirectHostFormPresentationTests
{
    [Theory]
    [InlineData("  sample pass  ")]
    [InlineData("user@example.test")]
    public void Paste_preserves_exact_single_line_text(string value)
    {
        Assert.True(DirectHostFormPresentation.CanPaste(value));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("  ")]
    [InlineData("sample\nsecret")]
    [InlineData("sample\tsecret")]
    public void Paste_rejects_empty_or_control_characters(string? value)
    {
        Assert.False(DirectHostFormPresentation.CanPaste(value));
    }

    [Fact]
    public void Mapping_requires_absolute_remote_directory_without_silently_rewriting_destination()
    {
        Assert.Contains("/", DirectHostFormPresentation.MappingError(". => core", "/"));
        Assert.Null(DirectHostFormPresentation.MappingError(". => /core", "/"));
    }

    [Theory]
    [InlineData("app => /elsewhere", "/core")]
    [InlineData("app => /core\napp => /core/other", "/")]
    [InlineData("../app => /core", "/")]
    [InlineData("app -> /core", "/")]
    [InlineData("app => /core/../escape", "/")]
    public void Mapping_rejects_unsafe_or_invalid_draft(string rules, string root)
    {
        Assert.NotNull(DirectHostFormPresentation.MappingError(rules, root));
    }

    [Fact]
    public void More_specific_mapping_stays_valid_alongside_repository_root()
    {
        Assert.Null(DirectHostFormPresentation.MappingError(". => /core\npublic => /public_html", "/"));
    }
    private static ServerProfile Host(string id,string account="user") => ServerProfilePolicy.Create(id,"Sample host","example.test",21,account,"/","credential-reference",ServerTransportKind.Ftps);

    [Fact]
    public void Host_picker_never_implicitly_selects_another_host()
    {
        var first=Host("first");var second=Host("second","other");
        Assert.Null(DirectHostFormPresentation.FindSelectedHost([],"first"));
        Assert.Null(DirectHostFormPresentation.FindSelectedHost([first],"unconfigured"));
        Assert.Null(DirectHostFormPresentation.FindSelectedHost([first],null));
        Assert.Null(DirectHostFormPresentation.FindSelectedHost([first,first],"first"));
        Assert.Null(DirectHostFormPresentation.FindSelectedHost([first with{UsesProjectDestination=true}],"first"));
        Assert.Same(second,DirectHostFormPresentation.FindSelectedHost([first,second],"second"));
    }

    [Fact]
    public void Host_picker_disambiguates_identical_titles_and_addresses_without_secrets()
    {
        var a=Host("first");var b=Host("second","other");
        Assert.Equal("FTPS · example.test:21 · user",DirectHostFormPresentation.ConnectionSummary(a));
        Assert.NotEqual(DirectHostFormPresentation.ConnectionSummary(a),DirectHostFormPresentation.ConnectionSummary(b));
        Assert.DoesNotContain("credential-reference",DirectHostFormPresentation.ConnectionSummary(a));
    }

}

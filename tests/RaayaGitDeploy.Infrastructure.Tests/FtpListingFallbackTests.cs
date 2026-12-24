using FluentFTP.Exceptions;
using RaayaGitDeploy.Infrastructure.Deployment;

namespace RaayaGitDeploy.Infrastructure.Tests;

public sealed class FtpListingFallbackTests
{
    [Theory]
    [InlineData("500")]
    [InlineData("501")]
    [InlineData("502")]
    [InlineData("504")]
    public async Task UnsupportedMetadataUsesListOnce(string code)
    {
        int fallback=0;
        var result=await FtpListingFallback.GetAsync(
            () => Task.FromException<int>(new FtpCommandException(code, "synthetic")),
            () => { fallback++; return Task.FromResult(7); });
        Assert.Equal(7,result); Assert.Equal(1,fallback);
    }
    [Theory]
    [InlineData("425")]
    [InlineData("530")]
    [InlineData("550")]
    public async Task DataLoginOrPathFailureNeverFallsBack(string code)
    {
        var error=new FtpCommandException(code,"synthetic");
        Assert.Same(error, await Assert.ThrowsAsync<FtpCommandException>(() => FtpListingFallback.GetAsync(
            () => Task.FromException<int>(error), () => throw new Exception("Unexpected fallback"))));
    }
    [Fact]
    public async Task SuccessNeverFallsBack()
    {
        Assert.Equal(3,await FtpListingFallback.GetAsync(()=>Task.FromResult(3),()=>throw new Exception("Unexpected fallback")));
    }
}

using RaayaGitDeploy.Android.Core.Direct;
using RaayaGitDeploy.Core.Deployment;
namespace RaayaGitDeploy.Android.Core.Tests.Direct;
public sealed class DirectSshCredentialsTests
{
    [Fact]
    public void KeysAndPasswordsAreMutuallyExclusiveAndFingerprintMustBeVerifiedSha256()
    {
        var fingerprint=Convert.ToBase64String(new byte[32]).TrimEnd('=');
        var valid=new DirectSshCredentials(null,Convert.ToBase64String("encrypted fixture"u8),"passphrase","SHA256:"+fingerprint);
        var recovered=DirectSshCredentials.Decode(valid.Encode());
        Assert.Equal(fingerprint,recovered.HostKeySha256);
        Assert.Equal(valid.KeyBase64,recovered.KeyBase64);
        Assert.Throws<ArgumentException>(()=>(valid with {Password="also password"}).Validate());
        Assert.Throws<ArgumentException>(()=>(valid with {HostKeySha256="MD5:123"}).Validate());
    }

    [Theory]
    [InlineData("same",4,RemoteBlobReadKind.Content)]
    [InlineData("longer",4,RemoteBlobReadKind.DifferentSize)]
    [InlineData("x",4,RemoteBlobReadKind.DifferentSize)]
    public async Task ReadIsBounded(string text,int length,RemoteBlobReadKind expected)
    {
        using var stream=new MemoryStream(System.Text.Encoding.UTF8.GetBytes(text));
        var result=await BoundedRemoteBlob.ReadAsync(stream,length,TestContext.Current.CancellationToken);
        Assert.Equal(expected,result.Kind);
        Assert.True(stream.Position<=length+1);
    }
}

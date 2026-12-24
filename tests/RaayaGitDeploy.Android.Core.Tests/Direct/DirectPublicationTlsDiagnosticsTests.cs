using System.Security.Authentication;
using System.Text.Json;
using RaayaGitDeploy.Android.Core.Direct;
using RaayaGitDeploy.Core.Deployment;

namespace RaayaGitDeploy.Android.Core.Tests.Direct;

public sealed partial class DirectDeploymentServiceTests
{
    [Theory]
    [InlineData(true, RemoteTlsFailureReason.CertificatePinChanged)]
    [InlineData(false, RemoteTlsFailureReason.HandshakeUnknown)]
    public async Task Tls_failure_preserves_unknown_and_only_serializes_safe_reason(bool typed, RemoteTlsFailureReason expected)
    {
        using var fixture = new Fixture();
        fixture.Git.Selective = true;
        fixture.Transport.RemoteFailure = typed ? new SyntheticTlsFailure() : new AuthenticationException("secret-test-value");
        var result = await fixture.Service.CompareCommitAsync("owner/repo", "main", HeadSha, new string('d',40), "prod", TestContext.Current.CancellationToken);
        Assert.Equal(DirectPublicationState.Unknown, result.State);
        Assert.Equal(1, result.Uncertain);
        Assert.Equal(DirectPublicationIssue.Certificate, result.Issue);
        Assert.Equal(expected, result.TlsFailureReason);
        var serialized = JsonSerializer.Serialize(result);
        Assert.DoesNotContain("secret-test-value", serialized);
        Assert.Equal(expected, JsonSerializer.Deserialize<DirectPublicationResult>(serialized)!.TlsFailureReason);
        const string oldJson = "{\"State\":0,\"Matched\":0,\"Different\":0,\"Skipped\":2,\"Uncertain\":1,\"TargetFingerprint\":\"test\",\"CheckedAt\":\"2026-01-01T00:00:00+00:00\",\"Issue\":4}";
        Assert.Null(JsonSerializer.Deserialize<DirectPublicationResult>(oldJson)!.TlsFailureReason);
    }

    private sealed class SyntheticTlsFailure() : AuthenticationException("secret-test-value"), IRemoteTlsFailure
    {
        public RemoteTlsFailureReason Reason => RemoteTlsFailureReason.CertificatePinChanged;
    }
}

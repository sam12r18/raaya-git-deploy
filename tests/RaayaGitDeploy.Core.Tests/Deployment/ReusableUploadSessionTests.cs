using RaayaGitDeploy.Core.Deployment;

namespace RaayaGitDeploy.Core.Tests.Deployment;

public sealed class ReusableUploadSessionTests
{
    private static readonly ServerProfile Profile = new("target", "Target", "example.test", 21,
        "deploy", "/app", ServerAuthenticationMode.ExternalCredentialReference, "ref", ServerTransportKind.Ftps);

    private static DeploymentOperation Upload(int index) =>
        new(DeploymentOperationKind.Upload, $"local-{index}.js", $"/app/assets/{index}.js");

    [Fact]
    public async Task ReusesOneConnectionAcrossReviewedFilesAndReportsEachResult()
    {
        var transport = new SessionTransport();
        var operations = Enumerable.Range(0, 79).Select(Upload).ToArray();
        var progress = new ProgressRecorder();
        var result = await new DeploymentExecutor(transport).ExecuteAsync(Profile, new(operations, false),
            TestContext.Current.CancellationToken, progress: progress, preferReusableUploadConnection: true);

        Assert.True(result.Succeeded);
        Assert.Equal(1, transport.Opens);
        Assert.Equal(1, transport.Closes);
        Assert.Equal(0, transport.LegacyUploads);
        Assert.Equal(operations.Select(x => x.RemotePath), transport.Paths);
        Assert.Equal(79, result.UploadedCount);
        Assert.Equal(operations, result.Items.Select(x => x.Operation).ToArray());
        Assert.Equal(79, progress.Events.Count(x => x.Bytes?.TransferredBytes == 10));
        Assert.Equal(79, progress.Events.Count(x => x.State == DeploymentTransferState.Succeeded));
    }

    [Fact]
    public async Task FailedFileIsNotRetriedAndOnlyLaterFileUsesNewSession()
    {
        var transport = new SessionTransport { FailPath = Upload(1).RemotePath };
        var operations = Enumerable.Range(0, 3).Select(Upload).ToArray();
        var result = await new DeploymentExecutor(transport).ExecuteAsync(Profile, new(operations, false),
            TestContext.Current.CancellationToken, preferReusableUploadConnection: true);

        Assert.False(result.Succeeded);
        Assert.Equal(2, transport.Opens);
        Assert.Equal(2, transport.Closes);
        Assert.Equal(operations.Select(x => x.RemotePath), transport.Paths);
        Assert.Equal([DeploymentItemStatus.Succeeded, DeploymentItemStatus.Failed, DeploymentItemStatus.Succeeded],
            result.Items.Select(x => x.Status).ToArray());
    }

    [Fact]
    public async Task FailedFileAndUncertainSessionCleanupBlocksSubsequentUploads()
    {
        var transport = new SessionTransport { FailPath = Upload(0).RemotePath, FailDispose = true };
        var operations = Enumerable.Range(0, 3).Select(Upload).ToArray();
        var result = await new DeploymentExecutor(transport).ExecuteAsync(Profile, new(operations, false),
            TestContext.Current.CancellationToken, preferReusableUploadConnection: true);

        Assert.False(result.Succeeded);
        Assert.Equal(1, transport.Opens);
        Assert.Equal(1, transport.Closes);
        Assert.Equal([operations[0].RemotePath], transport.Paths);
        Assert.Equal([DeploymentItemStatus.Failed, DeploymentItemStatus.Blocked, DeploymentItemStatus.Blocked],
            result.Items.Select(x => x.Status).ToArray());
    }

    [Fact]
    public async Task StopFinishesCurrentFileAndClosesSessionWithoutStartingNextFile()
    {
        using var stop = new CancellationTokenSource();
        var transport = new SessionTransport { StopAfterFile = stop };
        var operations = Enumerable.Range(0, 3).Select(Upload).ToArray();
        var result = await new DeploymentExecutor(transport).ExecuteAsync(Profile, new(operations, false),
            TestContext.Current.CancellationToken, stop.Token, preferReusableUploadConnection: true);

        Assert.True(result.Stopped);
        Assert.Equal(1, transport.Opens);
        Assert.Equal(1, transport.Closes);
        Assert.Equal([operations[0].RemotePath], transport.Paths);
        Assert.Equal([DeploymentItemStatus.Succeeded, DeploymentItemStatus.Blocked, DeploymentItemStatus.Blocked],
            result.Items.Select(x => x.Status).ToArray());
    }

    [Fact]
    public async Task HardCancellationDisposesTheActiveConnection()
    {
        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        var transport = new SessionTransport { CancelDuringFile = cancellation };
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => new DeploymentExecutor(transport).ExecuteAsync(
            Profile, new([Upload(0), Upload(1)], false), cancellation.Token, preferReusableUploadConnection: true));
        Assert.Equal(1, transport.Opens);
        Assert.Equal(1, transport.Closes);
        Assert.Equal([Upload(0).RemotePath], transport.Paths);
    }

    [Fact]
    public async Task MixedPlanAndLegacyCallerNeverOpenReusableSession()
    {
        var transport = new SessionTransport();
        var delete = new DeploymentOperation(DeploymentOperationKind.Delete, "", "/app/old.js");
        var result = await new DeploymentExecutor(transport).ExecuteAsync(Profile,
            new([delete, Upload(0), Upload(1)], false), TestContext.Current.CancellationToken, preferReusableUploadConnection: true);
        Assert.True(result.Succeeded);
        Assert.Equal(0, transport.Opens);
        Assert.Equal(2, transport.LegacyUploads);
        Assert.Equal([Upload(0).RemotePath, Upload(1).RemotePath, "delete:/app/old.js"], transport.Paths);
        transport = new SessionTransport();
        await new DeploymentExecutor(transport).ExecuteAsync(Profile, new([Upload(0), Upload(1)], false), TestContext.Current.CancellationToken);
        Assert.Equal(0, transport.Opens);
        Assert.Equal(2, transport.LegacyUploads);
    }

    [Fact]
    public async Task UnsupportedSessionFallsBackToExistingTransferWithoutProbingEveryFile()
    {
        var transport = new SessionTransport { Unsupported = true };
        var result = await new DeploymentExecutor(transport).ExecuteAsync(Profile, new([Upload(0), Upload(1), Upload(2)], false),
            TestContext.Current.CancellationToken, preferReusableUploadConnection: true);
        Assert.True(result.Succeeded);
        Assert.Equal(1, transport.Opens);
        Assert.Equal(3, transport.LegacyUploads);
        Assert.Equal(0, transport.Closes);
    }

    [Fact]
    public async Task StoppedBeforeFirstFileDoesNotOpenAnyConnection()
    {
        using var stop = new CancellationTokenSource();
        stop.Cancel();
        var transport = new SessionTransport();
        var result = await new DeploymentExecutor(transport).ExecuteAsync(Profile, new([Upload(0), Upload(1)], false),
            TestContext.Current.CancellationToken, stop.Token, preferReusableUploadConnection: true);
        Assert.True(result.Stopped);
        Assert.Equal(0, transport.Opens);
        Assert.Empty(transport.Paths);
    }

    private sealed class ProgressRecorder : IProgress<DeploymentTransferProgress>
    {
        public List<DeploymentTransferProgress> Events { get; } = [];
        public void Report(DeploymentTransferProgress value) => Events.Add(value);
    }

    private sealed class SessionTransport : IRemoteTransport
    {
        public int Opens, Closes, LegacyUploads;
        public List<string> Paths { get; } = [];
        public string? FailPath { get; init; }
        public CancellationTokenSource? StopAfterFile { get; init; }
        public CancellationTokenSource? CancelDuringFile { get; init; }
        public bool Unsupported { get; init; }
        public bool FailDispose { get; init; }

        public Task<IRemoteUploadSession?> OpenUploadSessionAsync(ServerProfile profile, CancellationToken token)
        { Opens++; return Task.FromResult<IRemoteUploadSession?>(Unsupported ? null : new Session(this)); }

        public Task TestConnectionAsync(ServerProfile profile, CancellationToken token) => Task.CompletedTask;
        public Task<IReadOnlyList<string>> ListAsync(ServerProfile profile, string path, CancellationToken token) => Task.FromResult<IReadOnlyList<string>>([]);
        public Task UploadAsync(ServerProfile profile, string local, string remote, CancellationToken token)
        { LegacyUploads++; Paths.Add(remote); return Task.CompletedTask; }
        public Task DeleteAsync(ServerProfile profile, string remote, CancellationToken token)
        { Paths.Add("delete:" + remote); return Task.CompletedTask; }

        private sealed class Session(SessionTransport owner) : IRemoteUploadSession
        {
            public Task UploadAsync(string local, string remote, IProgress<TransferByteProgress>? progress, CancellationToken token)
            {
                owner.Paths.Add(remote);
                progress?.Report(new(10, 10, 5));
                owner.StopAfterFile?.Cancel();
                owner.CancelDuringFile?.Cancel();
                token.ThrowIfCancellationRequested();
                if (remote == owner.FailPath) throw new IOException("Synthetic ambiguous transfer");
                return Task.CompletedTask;
            }
            public ValueTask DisposeAsync()
            {
                owner.Closes++;
                if (owner.FailDispose) throw new IOException("Synthetic close failure");
                return ValueTask.CompletedTask;
            }
        }
    }
}

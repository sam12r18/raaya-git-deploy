using RaayaGitDeploy.Core.Deployment;
using RaayaGitDeploy.Core.Git;
using RaayaGitDeploy.Presentation.Workspace;
using RaayaGitDeploy.Presentation.Deployment;

namespace RaayaGitDeploy.Presentation.Tests.Deployment;

public sealed class DeploymentWorkspaceViewModelTests
{
    [Fact]
    public async Task Preview_Uses_Shared_Queue_And_Selected_Server()
    {
        var root = Path.Combine(Path.GetTempPath(), "raaya-workbench-preview");
        var localPath = Path.Combine(root, "src", "App.cs");
        var profile = new ServerProfile("prod", "Production", "example.test", 22, "deploy", "/var/www/app", ServerAuthenticationMode.SshKey, "key:prod");
        var store = new FakeStore(profile);
        var queue = new DeploymentQueueViewModel();
        var transport = new FakeTransport();
        var servers = new ServersViewModel(store, transport);
        var sut = CreateSut(queue, servers, transport);
        await sut.LoadServersAsync(CancellationToken.None);
        queue.AddFile(localPath);
        var plan = sut.CreateDryRunPreview(root);
        Assert.True(plan.IsDryRun);
        var operation = Assert.Single(plan.Operations);
        Assert.Equal("/var/www/app/src/App.cs", operation.RemotePath);
    }

    [Fact]
    public async Task RefreshPreview_Exposes_Bindable_Dry_Run_State()
    {
        var root = Path.Combine(Path.GetTempPath(), "raaya-workbench-bindable-preview");
        var localPath = Path.Combine(root, "dist", "app.js");
        var profile = new ServerProfile("stage", "Staging", "stage.example.test", 22, "deploy", "/srv/app", ServerAuthenticationMode.SshKey, "key:stage");
        var queue = new DeploymentQueueViewModel();
        var transport = new FakeTransport();
        var sut = CreateSut(queue, new ServersViewModel(new FakeStore(profile), transport), transport);
        await sut.LoadServersAsync(CancellationToken.None);
        queue.AddFile(localPath);
        sut.RefreshDryRunPreview(root);
        Assert.NotNull(sut.PreviewPlan);
        Assert.True(sut.PreviewPlan!.IsDryRun);
        var operation = Assert.Single(sut.PreviewPlan.Operations);
        Assert.Equal("/srv/app/dist/app.js", operation.RemotePath);
    }

    [Fact]
    public void Preview_Requires_A_Selected_Server()
    {
        var transport = new FakeTransport();
        var sut = CreateSut(new DeploymentQueueViewModel(), new ServersViewModel(new FakeStore(), transport), transport);
        Assert.Throws<InvalidOperationException>(() => sut.CreateDryRunPreview(Path.GetTempPath()));
    }

    [Fact]
    public async Task Execute_Rejects_Queue_Changes_After_Dry_Run()
    {
        var root = Path.Combine(Path.GetTempPath(), "raaya-workbench-stale-queue");
        var profile = new ServerProfile("prod", "Production", "example.test", 22, "deploy", "/var/www/app", ServerAuthenticationMode.SshKey, "key:prod");
        var queue = new DeploymentQueueViewModel();
        var transport = new FakeTransport();
        var sut = CreateSut(queue, new ServersViewModel(new FakeStore(profile), transport), transport);
        await sut.LoadServersAsync(CancellationToken.None);
        queue.AddFile(Path.Combine(root, "first.txt"));
        sut.RefreshDryRunPreview(root);
        queue.AddFile(Path.Combine(root, "second.txt"));
        var error = await Assert.ThrowsAsync<InvalidOperationException>(() => sut.ExecuteAsync(root, CancellationToken.None));
        Assert.Contains("Run Dry Run again", error.Message, StringComparison.Ordinal);
        Assert.Empty(transport.Uploads);
    }

    [Fact]
    public async Task Execute_Rejects_Server_Changes_After_Dry_Run()
    {
        var root = Path.Combine(Path.GetTempPath(), "raaya-workbench-stale-server");
        var production = new ServerProfile("prod", "Production", "prod.example.test", 22, "deploy", "/var/www/app", ServerAuthenticationMode.SshKey, "key:prod");
        var staging = new ServerProfile("stage", "Staging", "stage.example.test", 22, "deploy", "/var/www/app", ServerAuthenticationMode.SshKey, "key:stage");
        var queue = new DeploymentQueueViewModel();
        var transport = new FakeTransport();
        var servers = new ServersViewModel(new FakeStore(production, staging), transport);
        var sut = CreateSut(queue, servers, transport);
        await sut.LoadServersAsync(CancellationToken.None);
        servers.SelectedProfile = production;
        queue.AddFile(Path.Combine(root, "app.txt"));
        sut.RefreshDryRunPreview(root);
        servers.SelectedProfile = staging;
        var error = await Assert.ThrowsAsync<InvalidOperationException>(() => sut.ExecuteAsync(root, CancellationToken.None));
        Assert.Contains("Run Dry Run again", error.Message, StringComparison.Ordinal);
        Assert.Empty(transport.Uploads);
    }

    [Fact]
    public async Task PrepareRetry_Requeues_Failed_Uploads_And_Restores_Server_Without_Reusing_Dry_Run()
    {
        var root = Path.Combine(Path.GetTempPath(), "raaya-workbench-retry");
        var failedPath = Path.Combine(root, "dist", "app.js");
        var successfulPath = Path.Combine(root, "dist", "style.css");
        var profile = new ServerProfile("prod", "Production", "example.test", 22, "deploy", "/var/www/app", ServerAuthenticationMode.SshKey, "key:prod");
        var queue = new DeploymentQueueViewModel();
        var transport = new FakeTransport();
        var servers = new ServersViewModel(new FakeStore(profile), transport);
        var sut = CreateSut(queue, servers, transport);
        await sut.LoadServersAsync(CancellationToken.None);
        queue.AddFile(successfulPath);
        sut.RefreshDryRunPreview(root);
        var entry = new DeploymentHistoryEntry("failed-run", DateTimeOffset.UtcNow, profile.Id, profile.DisplayName, false,
        [
            new(new DeploymentOperation(DeploymentOperationKind.Upload, failedPath, "/var/www/app/dist/app.js"), DeploymentItemStatus.Failed, "network error"),
            new(new DeploymentOperation(DeploymentOperationKind.Upload, successfulPath, "/var/www/app/dist/style.css"), DeploymentItemStatus.Succeeded)
        ]);
        sut.PrepareRetry(entry, root);
        var queued = Assert.Single(sut.Queue.Items);
        Assert.Equal(failedPath.Replace('\\', '/'), queued.LocalPath);
        Assert.Equal(profile, sut.Servers.SelectedProfile);
        Assert.Null(sut.PreviewPlan);
    }

    [Fact]
    public async Task PrepareRetry_Rejects_History_From_Different_Repository()
    {
        var root = Path.Combine(Path.GetTempPath(), "raaya-workbench-current-repo");
        var otherRoot = Path.Combine(Path.GetTempPath(), "raaya-workbench-other-repo");
        var profile = new ServerProfile("prod", "Production", "example.test", 22, "deploy", "/var/www/app", ServerAuthenticationMode.SshKey, "key:prod");
        var transport = new FakeTransport();
        var sut = CreateSut(new DeploymentQueueViewModel(), new ServersViewModel(new FakeStore(profile), transport), transport);
        await sut.LoadServersAsync(CancellationToken.None);
        var entry = new DeploymentHistoryEntry("other-run", DateTimeOffset.UtcNow, profile.Id, profile.DisplayName, false,
            [new(new DeploymentOperation(DeploymentOperationKind.Upload, Path.Combine(otherRoot, "app.js"), "/app.js"), DeploymentItemStatus.Failed, "network error")]);
        var error = Assert.Throws<InvalidOperationException>(() => sut.PrepareRetry(entry, root));
        Assert.Contains("original repository", error.Message, StringComparison.Ordinal);
        Assert.Empty(sut.Queue.Items);
    }

    [Fact]
    public async Task PrepareRetry_Rejects_Missing_Original_Server_Profile()
    {
        var root = Path.Combine(Path.GetTempPath(), "raaya-workbench-missing-profile");
        var transport = new FakeTransport();
        var sut = CreateSut(new DeploymentQueueViewModel(), new ServersViewModel(new FakeStore(), transport), transport);
        await sut.LoadServersAsync(CancellationToken.None);
        var entry = new DeploymentHistoryEntry("failed-run", DateTimeOffset.UtcNow, "deleted-profile", "Deleted server", false,
            [new(new DeploymentOperation(DeploymentOperationKind.Upload, Path.Combine(root, "app.js"), "/app.js"), DeploymentItemStatus.Failed, "network error")]);
        var error = Assert.Throws<InvalidOperationException>(() => sut.PrepareRetry(entry, root));
        Assert.Contains("no longer available", error.Message, StringComparison.Ordinal);
        Assert.Empty(sut.Queue.Items);
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(true, true)]
    public async Task Only_full_reviewed_git_range_advances_baseline(bool queueAll, bool advances)
    {
        var root=Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            File.WriteAllText(Path.Combine(root,"a.js"),"a");
            File.WriteAllText(Path.Combine(root,"b.js"),"b");
            var profile = new ServerProfile("prod","Production","example.test",22,"user","/public_html",ServerAuthenticationMode.SshKey,"key:prod");
            var transport=new FakeTransport();
            var history=new FakeHistoryStore();
            var queue=new DeploymentQueueViewModel();
            var git=new ReviewGitStub(new GitRepositoryContext(root,"main","target"));
            var planner=new DeploymentPlanner();
            var sut=new DeploymentWorkspaceViewModel(queue,new ServersViewModel(new FakeStore(profile),transport),
                new DeploymentDryRunViewModel(planner),planner,new DeploymentExecutor(transport),history,git);
            await sut.LoadServersAsync(CancellationToken.None);
            var required=new DeploymentQueueItem[] {new("a.js",DeploymentQueueSource.GitDetected),new("b.js",DeploymentQueueSource.GitDetected)};
            queue.AddGitChanges(root, queueAll ? [new GitChange("a.js",GitChangeKind.Modified),new GitChange("b.js",GitChangeKind.Modified)] : [new GitChange("a.js",GitChangeKind.Modified)]);
            await sut.RefreshPendingDryRunAsync(root,new PendingGitRange(root,"main","base","target",required),ServerTargetIdentity.Fingerprint(profile),CancellationToken.None);
            Assert.Equal(advances,sut.PreviewPlan?.Context?.CoversAllGitChanges);
            Assert.True((await sut.ExecuteAsync(root,CancellationToken.None)).Succeeded);
            var record=Assert.Single(await history.LoadAsync(CancellationToken.None));
            Assert.Equal(advances,record.BaselineAdvanced);
            Assert.Equal("target",record.ToHead);
            var baseline=await new DeploymentBaselineService(history).GetLastForTargetAsync(root,profile,CancellationToken.None);
            if(advances) Assert.Equal("target",baseline?.ToHead); else Assert.Null(baseline);
        }
        finally { Directory.Delete(root,true); }
    }

    [Fact]
    public async Task Changed_head_blocks_reviewed_range_before_remote_upload()
    {
        var root=Path.Combine(Path.GetTempPath(),Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            File.WriteAllText(Path.Combine(root,"app.js"),"bundle");
            var profile=new ServerProfile("prod","Production","example.test",22,"user","/public_html",ServerAuthenticationMode.SshKey,"key:prod");
            var transport=new FakeTransport();
            var git=new ReviewGitStub(new GitRepositoryContext(root,"main","target"));
            var planner=new DeploymentPlanner();
            var queue=new DeploymentQueueViewModel();
            var sut=new DeploymentWorkspaceViewModel(queue,new ServersViewModel(new FakeStore(profile),transport),
                new DeploymentDryRunViewModel(planner),planner,new DeploymentExecutor(transport),new FakeHistoryStore(),git);
            await sut.LoadServersAsync(CancellationToken.None);
            queue.AddGitChanges(root,[new GitChange("app.js",GitChangeKind.Modified)]);
            var range=new PendingGitRange(root,"main","base","target",[new("app.js",DeploymentQueueSource.GitDetected)]);
            await sut.RefreshPendingDryRunAsync(root,range,ServerTargetIdentity.Fingerprint(profile),CancellationToken.None);
            git.Context=git.Context with {HeadSha="other"};
            await Assert.ThrowsAsync<InvalidOperationException>(()=>sut.ExecuteAsync(root,CancellationToken.None));
            Assert.Empty(transport.Uploads);
        }
        finally { Directory.Delete(root,true); }
    }

    [Fact]
    public async Task Stopped_full_range_is_recorded_without_advancing_baseline_and_upload_can_be_requeued()
    {
        var root = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        using var stop = new CancellationTokenSource();
        try
        {
            File.WriteAllText(Path.Combine(root, "a.js"), "one");
            File.WriteAllText(Path.Combine(root, "b.js"), "two");
            var profile = new ServerProfile("prod", "Production", "example.test", 22, "user", "/public_html", ServerAuthenticationMode.SshKey, "key:prod");
            var transport = new FakeTransport { AfterUpload = stop.Cancel };
            var history = new FakeHistoryStore();
            var queue = new DeploymentQueueViewModel();
            var git = new ReviewGitStub(new GitRepositoryContext(root, "main", "target"));
            var planner = new DeploymentPlanner();
            var sut = new DeploymentWorkspaceViewModel(queue, new ServersViewModel(new FakeStore(profile), transport),
                new DeploymentDryRunViewModel(planner), planner, new DeploymentExecutor(transport), history, git);
            await sut.LoadServersAsync(CancellationToken.None);
            queue.AddGitChanges(root, [new GitChange("a.js", GitChangeKind.Modified), new GitChange("b.js", GitChangeKind.Modified)]);
            var required = new DeploymentQueueItem[] { new("a.js", DeploymentQueueSource.GitDetected), new("b.js", DeploymentQueueSource.GitDetected) };
            await sut.RefreshPendingDryRunAsync(root, new PendingGitRange(root, "main", "base", "target", required), ServerTargetIdentity.Fingerprint(profile), CancellationToken.None);

            var result = await sut.ExecuteAsync(root, CancellationToken.None, stop.Token);

            Assert.True(result.Stopped);
            Assert.False(result.Succeeded);
            Assert.Single(transport.Uploads);
            Assert.False(sut.LastBaselineAdvanced);
            var record = Assert.Single(await history.LoadAsync(CancellationToken.None));
            Assert.False(record.Succeeded);
            Assert.False(record.BaselineAdvanced);
            Assert.Equal(2, record.Items.Count);
            Assert.Null(await new DeploymentBaselineService(history).GetLastForTargetAsync(root, profile, CancellationToken.None));

            sut.PrepareRetry(record, root);
            Assert.EndsWith("b.js", Assert.Single(sut.Queue.Items).LocalPath, StringComparison.Ordinal);
            Assert.Null(sut.PreviewPlan);
        }
        finally { Directory.Delete(root, true); }
    }

    [Fact]
    public async Task HistoryQueuePinsHeadAndTargetAndNeverAdvancesBaseline()
    {
        var root = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            File.WriteAllText(Path.Combine(root, "app.js"), "current HEAD");
            var target = new ServerProfile("prod", "Production", "example.test", 22, "user", "/public_html", ServerAuthenticationMode.SshKey, "key:prod");
            var other = target with { Id = "other", Host = "other.example.test" };
            var queue = new DeploymentQueueViewModel();
            var planner = new DeploymentPlanner();
            var transport = new FakeTransport();
            var history = new FakeHistoryStore();
            var git = new ReviewGitStub(new GitRepositoryContext(root, "main", "target"));
            var servers = new ServersViewModel(new FakeStore(target, other), transport);
            var sut = new DeploymentWorkspaceViewModel(queue, servers, new DeploymentDryRunViewModel(planner), planner, new DeploymentExecutor(transport), history, git);
            await sut.LoadServersAsync(CancellationToken.None);
            servers.SelectedProfile = target;
            queue.AddHistorySelection(new HistoryDeploymentPreview(git.Context, [new("app.js", GitChangeKind.Modified)], 1), ServerTargetIdentity.Fingerprint(target));
            var selected = queue.HistoryContext!;
            Assert.Throws<InvalidOperationException>(() => sut.RefreshDryRunPreview(root));
            servers.SelectedProfile = other;
            await Assert.ThrowsAsync<InvalidOperationException>(() => sut.RefreshPendingDryRunAsync(root, selected.Range, selected.TargetFingerprint, CancellationToken.None));
            servers.SelectedProfile = target;
            await sut.RefreshPendingDryRunAsync(root, selected.Range, selected.TargetFingerprint, CancellationToken.None);
            Assert.False(sut.PreviewPlan!.Context!.CoversAllGitChanges);
            git.Context = git.Context with { HeadSha = "different" };
            await Assert.ThrowsAsync<InvalidOperationException>(() => sut.ExecuteAsync(root, CancellationToken.None));
            Assert.Empty(transport.Uploads);
            git.Context = git.Context with { HeadSha = "target" };
            await sut.RefreshPendingDryRunAsync(root, selected.Range, selected.TargetFingerprint, CancellationToken.None);
            Assert.True((await sut.ExecuteAsync(root, CancellationToken.None)).Succeeded);
            Assert.False(sut.LastBaselineAdvanced);
            Assert.False(Assert.Single(await history.LoadAsync(CancellationToken.None)).BaselineAdvanced);
        }
        finally { Directory.Delete(root, true); }
    }

    [Fact]
    public async Task DirectUploadReviewsExactTargetWithoutTouchingQueueAndNeverDeletesOrAdvances()
    {
        var root = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            var path = Path.Combine(root, "app.js");
            File.WriteAllText(path, "current");
            var target = new ServerProfile("target", "Target", "card.example.test", 22, "user", "/public_html", ServerAuthenticationMode.SshKey, "key:target");
            var other = target with { Id = "other", Host = "other.example.test", RemoteRoot = "/wrong" };
            var queue = new DeploymentQueueViewModel();
            var planner = new DeploymentPlanner();
            var transport = new FakeTransport();
            var history = new FakeHistoryStore();
            var git = new ReviewGitStub(new GitRepositoryContext(root, "main", "target"));
            var servers = new ServersViewModel(new FakeStore(other, target), transport);
            var sut = new DeploymentWorkspaceViewModel(queue, servers, new DeploymentDryRunViewModel(planner), planner, new DeploymentExecutor(transport), history, git);
            await sut.LoadServersAsync(CancellationToken.None);
            // An existing queue must remain untouched until the user expressly accepts replacement.
            queue.AddGitChanges(root, [new("other.js", GitChangeKind.Modified)]);
            var version = queue.Version;
            var direct = await sut.PrepareDirectUploadAsync(new HistoryDeploymentPreview(git.Context, [new("app.js", GitChangeKind.Modified), new("obsolete.js", GitChangeKind.Deleted)], 2), target, CancellationToken.None);
            Assert.Equal(version, queue.Version);
            Assert.Equal(other, servers.SelectedProfile);
            Assert.Empty(transport.Uploads);
            Assert.Equal("/public_html/app.js", Assert.Single(direct.PreviewReview!.Operations, operation => operation.Kind == DeploymentOperationKind.Upload).RemotePath);
            Assert.Equal(0, direct.PreviewReview.DeleteCount);
            Assert.Equal(1, direct.PreviewReview.SkipCount);
            Assert.Contains("does not delete", Assert.Single(direct.PreviewReview.SkippedOperations).SkipReason);
            Assert.Throws<InvalidOperationException>(() => sut.AdoptDirectUpload(direct, false));
            sut.AdoptDirectUpload(direct, true);
            Assert.Equal(target, servers.SelectedProfile);
            var partial = await sut.ExecuteAsync(root, CancellationToken.None);
            Assert.False(partial.Succeeded);
            Assert.Equal(1, partial.UploadedCount);
            Assert.Equal(1, partial.SkippedCount);
            Assert.Equal("/public_html/app.js", Assert.Single(transport.Uploads).RemotePath);
            Assert.False(sut.LastBaselineAdvanced);
            Assert.False(Assert.Single(await history.LoadAsync(CancellationToken.None)).BaselineAdvanced);
        }
        finally { Directory.Delete(root, true); }
    }

    [Fact]
    public async Task QuickDirectUploadRetainsAdvancedQueueAndItsDifferentTarget()
    {
        var root=Path.Combine(Path.GetTempPath(),Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try{
            File.WriteAllText(Path.Combine(root,"app.js"),"app");
            File.WriteAllText(Path.Combine(root,"other.js"),"other");
            var target=new ServerProfile("target","Target","card.example.test",22,"user","/public_html",ServerAuthenticationMode.SshKey,"key:target");
            var other=target with{Id="other",Host="other.example.test"};
            var queue=new DeploymentQueueViewModel();var planner=new DeploymentPlanner();var transport=new FakeTransport();
            var git=new ReviewGitStub(new GitRepositoryContext(root,"main","target"));
            var servers=new ServersViewModel(new FakeStore(other,target),transport);
            var sut=new DeploymentWorkspaceViewModel(queue,servers,new DeploymentDryRunViewModel(planner),planner,new DeploymentExecutor(transport),new FakeHistoryStore(),git);
            await sut.LoadServersAsync(CancellationToken.None);
            queue.AddGitChanges(root,[new("other.js",GitChangeKind.Modified)]);
            var version=queue.Version;
            var direct=await sut.PrepareDirectUploadAsync(new HistoryDeploymentPreview(git.Context,[new("app.js",GitChangeKind.Modified)],1),target,CancellationToken.None);
            var result=await sut.ExecuteQuickDirectUploadAsync(direct,root,false,CancellationToken.None);
            Assert.Equal(1,result.UploadedCount);
            Assert.Equal(version,queue.Version);
            Assert.Equal(other,servers.SelectedProfile);
            Assert.Equal("other.js",Path.GetFileName(Assert.Single(queue.Items).LocalPath));
            Assert.False(sut.LastBaselineAdvanced);
        }finally{Directory.Delete(root,true);}
    }

    [Fact]
    public async Task DirectUploadRetainsOriginalFileSnapshotAndRejectsChangeAfterConfirmation()
    {
        var root = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            var path = Path.Combine(root, "app.js");
            File.WriteAllText(path, "current");
            var target = new ServerProfile("target", "Target", "card.example.test", 22, "user", "/public_html", ServerAuthenticationMode.SshKey, "key:target");
            var queue = new DeploymentQueueViewModel();
            var planner = new DeploymentPlanner();
            var transport = new FakeTransport();
            var git = new ReviewGitStub(new GitRepositoryContext(root, "main", "target"));
            var servers = new ServersViewModel(new FakeStore(target), transport);
            var sut = new DeploymentWorkspaceViewModel(queue, servers, new DeploymentDryRunViewModel(planner), planner, new DeploymentExecutor(transport), new FakeHistoryStore(), git);
            await sut.LoadServersAsync(CancellationToken.None);
            var direct = await sut.PrepareDirectUploadAsync(new HistoryDeploymentPreview(git.Context, [new("app.js", GitChangeKind.Modified)], 1), target, CancellationToken.None);
            File.WriteAllText(path, "changed");
            sut.AdoptDirectUpload(direct, false);
            await Assert.ThrowsAsync<InvalidOperationException>(() => sut.ExecuteAsync(root, CancellationToken.None));
            Assert.Empty(transport.Uploads);
        }
        finally { Directory.Delete(root, true); }
    }

    [Fact]
    public async Task DirectQueueSelectionIgnoresUnselectedUnmappedRowsPreservesSourceAndOnlyRemovesExplicitSuccesses()
    {
        var root = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(Path.Combine(root, "docs"));
        Directory.CreateDirectory(Path.Combine(root, "public"));
        try
        {
            File.WriteAllText(Path.Combine(root, "public", "app.js"), "current");
            File.WriteAllText(Path.Combine(root, "docs", "one.md"), "docs");
            File.WriteAllText(Path.Combine(root, "docs", "two.md"), "docs");
            var target = new ServerProfile("target", "Target", "damcheck.example.test", 22, "user", "/", ServerAuthenticationMode.SshKey, "key:target",
                PathMappings: [new("public", "/public_html")]);
            var other = target with { Id = "other", Host = "other.example.test" };
            var queue = new DeploymentQueueViewModel();
            var planner = new DeploymentPlanner();
            var transport = new FakeTransport();
            var git = new ReviewGitStub(new GitRepositoryContext(root, "main", "target"));
            var servers = new ServersViewModel(new FakeStore(other, target), transport);
            var sut = new DeploymentWorkspaceViewModel(queue, servers, new DeploymentDryRunViewModel(planner), planner, new DeploymentExecutor(transport), new FakeHistoryStore(), git);
            await sut.LoadServersAsync(CancellationToken.None);
            queue.AddRepositoryPath(root, "public/app.js", generated: true);
            queue.AddGitChanges(root, [new("docs/one.md", GitChangeKind.Modified), new("docs/two.md", GitChangeKind.Modified)]);
            var version = queue.Version;
            var selected = new[] { queue.Items[0] };
            var mixed = await sut.PrepareSelectedQueueUploadAsync(git.Context, queue.Items.ToArray(), target, version, CancellationToken.None);
            Assert.Equal(1, mixed.PreviewReview!.UploadCount);
            Assert.Equal(2, mixed.PreviewReview.SkipCount);
            Assert.Contains(mixed.PreviewReview.SkippedOperations, item => item.SkipReason!.Contains("one.md"));
            Assert.Contains(mixed.PreviewReview.SkippedOperations, item => item.SkipReason!.Contains("two.md"));
            var reviewed = await sut.PrepareSelectedQueueUploadAsync(git.Context, selected, target, version, CancellationToken.None);
            Assert.Equal(DeploymentQueueSource.GeneratedRule, Assert.Single(reviewed.Queue.Items).Source);
            Assert.Equal("/public_html/app.js", Assert.Single(reviewed.PreviewReview!.Operations).RemotePath);
            Assert.Equal(3, queue.Items.Count);
            Assert.Empty(transport.Uploads);
            Assert.True((await sut.ExecuteSelectedQueueUploadAsync(reviewed, root, version, selected, removeSuccessful: false, CancellationToken.None)).Succeeded);
            Assert.Equal(3, queue.Items.Count);
            Assert.Equal(other, servers.SelectedProfile);
            Assert.False(sut.LastBaselineAdvanced);
            var all = queue.Items.ToArray();
            var reviewedAgain = await sut.PrepareSelectedQueueUploadAsync(git.Context, all, target, version, CancellationToken.None);
            var partial = await sut.ExecuteSelectedQueueUploadAsync(reviewedAgain, root, version, all, removeSuccessful: true, CancellationToken.None);
            Assert.False(partial.Succeeded);
            Assert.Equal(1, partial.UploadedCount);
            Assert.Equal(2, partial.SkippedCount);
            Assert.Equal(2, queue.Items.Count);
            Assert.All(queue.Items, item => Assert.Contains("docs", item.LocalPath));
            Assert.Equal(other, servers.SelectedProfile);
            Assert.False(sut.LastBaselineAdvanced);
        }
        finally { Directory.Delete(root, true); }
    }

    [Fact]
    public async Task OrdinaryQueueAndDirectHistorySkipUnmappedAndPersistPartialReportWithoutBaseline()
    {
        var root = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(Path.Combine(root, "docs")); Directory.CreateDirectory(Path.Combine(root, "public"));
        try
        {
            File.WriteAllText(Path.Combine(root, "public", "app.js"), "current");
            File.WriteAllText(Path.Combine(root, "docs", "one.md"), "docs");
            var mappings = new List<DeploymentPathMapping> { new("public", "/public_html") };
            var target = new ServerProfile("target", "Target", "example.test", 22, "user", "/", ServerAuthenticationMode.SshKey, "key:target", PathMappings: mappings);
            var queue = new DeploymentQueueViewModel();
            var planner = new DeploymentPlanner();
            var transport = new FakeTransport();
            var git = new ReviewGitStub(new GitRepositoryContext(root, "main", "target"));
            var servers = new ServersViewModel(new FakeStore(target), transport);
            var history = new FakeHistoryStore();
            var sut = new DeploymentWorkspaceViewModel(queue, servers, new DeploymentDryRunViewModel(planner), planner, new DeploymentExecutor(transport), history, git);
            await sut.LoadServersAsync(CancellationToken.None);
            queue.AddGitChanges(root, [new("public/app.js", GitChangeKind.Modified), new("docs/one.md", GitChangeKind.Modified)]);
            var range = new PendingGitRange(root, "main", "previous", "target", [new("public/app.js", DeploymentQueueSource.GitSelection), new("docs/one.md", DeploymentQueueSource.GitSelection)], CanAdvanceBaseline: true);
            await sut.RefreshPendingDryRunAsync(root, range, ServerTargetIdentity.Fingerprint(target), CancellationToken.None);
            Assert.False(sut.PreviewPlan!.Context!.CoversAllGitChanges);
            Assert.Equal(1, sut.PreviewReview!.SkipCount);
            var partial = await sut.ExecuteAsync(root, CancellationToken.None);
            Assert.False(partial.Succeeded);
            Assert.Equal(1, partial.UploadedCount);
            Assert.Equal(1, partial.SkippedCount);
            Assert.False(sut.LastBaselineAdvanced);
            var entry = Assert.Single(await history.LoadAsync(CancellationToken.None));
            Assert.Equal(1, entry.SkippedCount);
            Assert.False(entry.BaselineAdvanced);
            Assert.Contains(entry.Items, item => item.Status == DeploymentItemStatus.Skipped && item.Error!.Contains("docs/one.md"));
            queue.Clear();
            var direct = await sut.PrepareDirectUploadAsync(new HistoryDeploymentPreview(git.Context, [new("docs/one.md", GitChangeKind.Modified)], 1), target, CancellationToken.None);
            Assert.Equal(0, direct.PreviewReview!.UploadCount);
            Assert.Equal(1, direct.PreviewReview.SkipCount);
            sut.AdoptDirectUpload(direct, false);
            var allSkipped = await sut.ExecuteAsync(root, CancellationToken.None);
            Assert.False(allSkipped.Succeeded);
            Assert.Equal(1, allSkipped.SkippedCount);
            Assert.Single(transport.Uploads);
            Assert.Equal(2, (await history.LoadAsync(CancellationToken.None)).Count);
            queue.Clear();
            var reviewed = await sut.PrepareDirectUploadAsync(new HistoryDeploymentPreview(git.Context, [new("public/app.js", GitChangeKind.Modified), new("docs/one.md", GitChangeKind.Modified)], 1), target, CancellationToken.None);
            sut.AdoptDirectUpload(reviewed, false);
            mappings.Add(new("docs", "/docs"));
            await Assert.ThrowsAsync<InvalidOperationException>(() => sut.ExecuteAsync(root, CancellationToken.None));
            Assert.Single(transport.Uploads);
        }
        finally { Directory.Delete(root, true); }
    }

    [Fact]
    public async Task ProjectBrowserSkipsUnmappedSensitiveFileButStillRequiresApprovalForMappedSensitiveFile()
    {
        var root = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(Path.Combine(root, "public"));
        try
        {
            File.WriteAllText(Path.Combine(root, "public", "app.js"), "app");
            File.WriteAllText(Path.Combine(root, "public", "private.pem"), "key");
            File.WriteAllText(Path.Combine(root, "private.pem"), "unmapped key");
            var target = new ServerProfile("target", "Target", "example.test", 22, "user", "/", ServerAuthenticationMode.SshKey, "key:target", PathMappings: [new("public", "/public_html")]);
            var planner = new DeploymentPlanner();
            var transport = new FakeTransport();
            var servers = new ServersViewModel(new FakeStore(target), transport);
            var sut = new DeploymentWorkspaceViewModel(new DeploymentQueueViewModel(), servers, new DeploymentDryRunViewModel(planner), planner, new DeploymentExecutor(transport), new FakeHistoryStore());
            await sut.LoadServersAsync(CancellationToken.None);
            var reviewed = await sut.PrepareProjectFilesUploadAsync(root, ["public/app.js", "private.pem"], target, CancellationToken.None);
            var result = await sut.ExecuteProjectFilesUploadAsync(reviewed, root, false, CancellationToken.None);
            Assert.Equal(1, result.UploadedCount);
            Assert.Equal(1, result.SkippedCount);
            Assert.Single(transport.Uploads);
            reviewed = await sut.PrepareProjectFilesUploadAsync(root, ["public/private.pem", "private.pem"], target, CancellationToken.None);
            await Assert.ThrowsAsync<InvalidOperationException>(() => sut.ExecuteProjectFilesUploadAsync(reviewed, root, false, CancellationToken.None));
            Assert.Single(transport.Uploads);
            result = await sut.ExecuteProjectFilesUploadAsync(reviewed, root, true, CancellationToken.None);
            Assert.Equal(1, result.UploadedCount);
            Assert.Equal(1, result.SkippedCount);
            Assert.Equal(2, transport.Uploads.Count);
        }
        finally { Directory.Delete(root, true); }
    }

    [Fact]
    public async Task DirectQueueSelectionHonorsLongestRaayaCardMappingAndBlocksDestinationCollision()
    {
        var root = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            foreach (var relative in new[] { "api/public/index.php", "api/app/Service.php", "web/dist/index.html", "api/public/app/index.html" })
            {
                var full = Path.Combine(root, relative);
                Directory.CreateDirectory(Path.GetDirectoryName(full)!);
                File.WriteAllText(full, relative);
            }
            var target = new ServerProfile("target", "Target", "damcheck.example.test", 22, "user", "/", ServerAuthenticationMode.SshKey, "key:target",
                PathMappings: [new("api/public", "/card.raayasun.ir"), new("web/dist", "/card.raayasun.ir/app"), new("api", "/card.raayasun.core")]);
            var queue = new DeploymentQueueViewModel();
            var planner = new DeploymentPlanner();
            var transport = new FakeTransport();
            var git = new ReviewGitStub(new GitRepositoryContext(root, "main", "target"));
            var servers = new ServersViewModel(new FakeStore(target), transport);
            var sut = new DeploymentWorkspaceViewModel(queue, servers, new DeploymentDryRunViewModel(planner), planner, new DeploymentExecutor(transport), new FakeHistoryStore(), git);
            await sut.LoadServersAsync(CancellationToken.None);
            queue.AddGitChanges(root, [new("api/public/index.php", GitChangeKind.Modified), new("api/app/Service.php", GitChangeKind.Modified), new("web/dist/index.html", GitChangeKind.Modified), new("api/public/app/index.html", GitChangeKind.Modified)]);
            var version = queue.Version;
            var reviewed = await sut.PrepareSelectedQueueUploadAsync(git.Context, queue.Items.Take(3).ToArray(), target, version, CancellationToken.None);
            Assert.Equal(new[] { "/card.raayasun.ir/index.php", "/card.raayasun.core/app/Service.php", "/card.raayasun.ir/app/index.html" }, reviewed.PreviewReview!.Operations.Select(operation => operation.RemotePath));
            var conflict = await Assert.ThrowsAsync<InvalidOperationException>(() => sut.PrepareSelectedQueueUploadAsync(git.Context, queue.Items.ToArray(), target, version, CancellationToken.None));
            Assert.Contains("same remote file", conflict.Message);
            Assert.Empty(transport.Uploads);
        }
        finally { Directory.Delete(root, true); }
    }

    [Fact]
    public async Task ProjectFilesUploadAllowsUntrackedBuildOutputsAndHiddenFilesAndPreservesAdvancedQueue()
    {
        var root = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(Path.Combine(root, "web", "dist"));
        try
        {
            File.WriteAllText(Path.Combine(root, "web", "dist", "app.js"), "output");
            File.WriteAllText(Path.Combine(root, ".htaccess"), "configuration");
            File.WriteAllText(Path.Combine(root, ".env"), "SECRET=example");
            File.WriteAllText(Path.Combine(root, "private.pem"), "example test key");
            var target = new ServerProfile("target", "Target", "card.example.test", 22, "user", "/", ServerAuthenticationMode.SshKey, "key:target",
                PathMappings: [new(".", "/core"), new("web/dist", "/public_html/app")]);
            var other = target with { Id = "other", Host = "other.example.test" };
            var queue = new DeploymentQueueViewModel();
            var planner = new DeploymentPlanner();
            var transport = new FakeTransport();
            // No Git service at all: local files need not be committed or clean.
            var servers = new ServersViewModel(new FakeStore(other, target), transport);
            var sut = new DeploymentWorkspaceViewModel(queue, servers, new DeploymentDryRunViewModel(planner), planner, new DeploymentExecutor(transport), new FakeHistoryStore());
            await sut.LoadServersAsync(CancellationToken.None);
            queue.AddGitChanges(root, [new("existing.cs", GitChangeKind.Modified)]);
            var version = queue.Version;
            var blocked = await sut.PrepareProjectFilesUploadAsync(root, [".env"], target, CancellationToken.None);
            Assert.Equal(0, blocked.PreviewReview!.UploadCount);
            Assert.Contains("Protected local path", Assert.Single(blocked.PreviewReview.SkippedOperations).SkipReason!);
            var skippedOnly = await sut.ExecuteProjectFilesUploadAsync(blocked, root, false, CancellationToken.None);
            Assert.Equal(1, skippedOnly.SkippedCount);
            Assert.Empty(transport.Uploads);
            var reviewed = await sut.PrepareProjectFilesUploadAsync(root, [".htaccess", "web/dist/app.js", "private.pem"], target, CancellationToken.None);
            Assert.All(reviewed.Queue.Items, item => Assert.Equal(DeploymentQueueSource.ManualFile, item.Source));
            Assert.Equal(new[] { "/core/.htaccess", "/public_html/app/app.js", "/core/private.pem" }, reviewed.PreviewReview!.Operations.Select(operation => operation.RemotePath));
            Assert.Empty(transport.Uploads);
            await Assert.ThrowsAsync<InvalidOperationException>(() => sut.ExecuteProjectFilesUploadAsync(reviewed, root, false, CancellationToken.None));
            Assert.Empty(transport.Uploads);
            Assert.True((await sut.ExecuteProjectFilesUploadAsync(reviewed, root, true, CancellationToken.None)).Succeeded);
            Assert.Equal(3, transport.Uploads.Count);
            Assert.Equal(version, queue.Version);
            Assert.Equal(other, servers.SelectedProfile);
            Assert.False(sut.LastBaselineAdvanced);
        }
        finally { Directory.Delete(root, true); }
    }

    [Fact]
    public async Task ProjectFileUploadRejectsChangedSnapshotAfterReview()
    {
        var root = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            var file = Path.Combine(root, "output.js");
            File.WriteAllText(file, "initial");
            var target = new ServerProfile("target", "Target", "example.test", 22, "user", "/", ServerAuthenticationMode.SshKey, "key:target");
            var planner = new DeploymentPlanner();
            var transport = new FakeTransport();
            var servers = new ServersViewModel(new FakeStore(target), transport);
            var sut = new DeploymentWorkspaceViewModel(new DeploymentQueueViewModel(), servers, new DeploymentDryRunViewModel(planner),
                planner, new DeploymentExecutor(transport), new FakeHistoryStore());
            await sut.LoadServersAsync(CancellationToken.None);
            var reviewed = await sut.PrepareProjectFilesUploadAsync(root, ["output.js"], target, CancellationToken.None);
            File.WriteAllText(file, "changed");
            await Assert.ThrowsAsync<InvalidOperationException>(() => sut.ExecuteProjectFilesUploadAsync(reviewed, root, false, CancellationToken.None));
            Assert.Empty(transport.Uploads);
        }
        finally { Directory.Delete(root, true); }
    }

    [Fact]
    public async Task AddProjectFolderFilesToQueueUsesManualMappingAndRequiresSensitiveConfirmation()
    {
        var root = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(Path.Combine(root, "web", "dist"));
        try
        {
            File.WriteAllText(Path.Combine(root, "web", "dist", "app.js"), "generated");
            File.WriteAllText(Path.Combine(root, "web", "dist", "private.pem"), "example test key");
            var target = new ServerProfile("target", "Target", "example.test", 22, "user", "/", ServerAuthenticationMode.SshKey, "key:target",
                PathMappings: [new("web/dist", "/card.raayasun.ir/app")]);
            var planner = new DeploymentPlanner();
            var transport = new FakeTransport();
            var servers = new ServersViewModel(new FakeStore(target), transport);
            var queue = new DeploymentQueueViewModel();
            var sut = new DeploymentWorkspaceViewModel(queue, servers, new DeploymentDryRunViewModel(planner),
                planner, new DeploymentExecutor(transport), new FakeHistoryStore());
            await sut.LoadServersAsync(CancellationToken.None);
            Assert.Equal(2, queue.AddProjectFiles(root, ["web/dist/app.js", "web/dist/private.pem"]));
            Assert.Equal(0, queue.AddProjectFiles(root, ["web/dist/app.js"]));
            Assert.All(queue.Items, item => Assert.Equal(DeploymentQueueSource.ProjectBrowser, item.Source));
            Assert.Throws<InvalidOperationException>(() => queue.AddProjectFiles(root, ["../outside"]));
            Assert.Equal(2, queue.Items.Count);
            sut.RefreshDryRunPreview(root);
            Assert.Equal(new[] { "/card.raayasun.ir/app/app.js", "/card.raayasun.ir/app/private.pem" }, sut.PreviewReview!.Operations.Select(operation => operation.RemotePath));
            Assert.Empty(transport.Uploads);
            await Assert.ThrowsAsync<InvalidOperationException>(() => sut.ExecuteAsync(root, CancellationToken.None));
            Assert.Empty(transport.Uploads);
            Assert.True((await sut.ExecuteAsync(root, CancellationToken.None, sensitiveConfirmed: true)).Succeeded);
            Assert.Equal(2, transport.Uploads.Count);
            Assert.False(sut.LastBaselineAdvanced);
            var context = new GitRepositoryContext(root, "main", "head");
            var reviewed = await sut.PrepareSelectedQueueUploadAsync(context, queue.Items.ToArray(), target, queue.Version, CancellationToken.None);
            await Assert.ThrowsAsync<InvalidOperationException>(() => sut.ExecuteSelectedQueueUploadAsync(reviewed, root, queue.Version, queue.Items.ToArray(), false, CancellationToken.None));
            Assert.Equal(2, transport.Uploads.Count);
            Assert.True((await sut.ExecuteSelectedQueueUploadAsync(reviewed, root, queue.Version, queue.Items.ToArray(), false, CancellationToken.None, sensitiveConfirmed: true)).Succeeded);
            Assert.Equal(4, transport.Uploads.Count);
        }
        finally { Directory.Delete(root, true); }
    }

    [Fact]
    public async Task MixedQueueRetainsGitItemsAndBrowserFilesButNeverAdvancesBaseline()
    {
        var root = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(Path.Combine(root, "dist"));
        try
        {
            File.WriteAllText(Path.Combine(root, "app.js"), "committed");
            File.WriteAllText(Path.Combine(root, "dist", "build.js"), "generated");
            var target = new ServerProfile("target", "Target", "example.test", 22, "user", "/", ServerAuthenticationMode.SshKey, "key:target",
                PathMappings: [new(".", "/core"), new("dist", "/public_html")]);
            var planner = new DeploymentPlanner();
            var transport = new FakeTransport();
            var git = new ReviewGitStub(new GitRepositoryContext(root, "main", "target"));
            var servers = new ServersViewModel(new FakeStore(target), transport);
            var queue = new DeploymentQueueViewModel();
            var sut = new DeploymentWorkspaceViewModel(queue, servers, new DeploymentDryRunViewModel(planner),
                planner, new DeploymentExecutor(transport), new FakeHistoryStore(), git);
            await sut.LoadServersAsync(CancellationToken.None);
            queue.AddGitChanges(root, [new("app.js", GitChangeKind.Modified)]);
            Assert.Equal(1, queue.AddProjectFiles(root, ["dist/build.js"]));
            Assert.Equal(2, queue.Items.Count);
            var range = new PendingGitRange(root, "main", "previous", "target", [new("app.js", DeploymentQueueSource.GitSelection)], CanAdvanceBaseline: true);
            await sut.RefreshPendingDryRunAsync(root, range, ServerTargetIdentity.Fingerprint(target), CancellationToken.None);
            Assert.Equal(new[] { "/core/app.js", "/public_html/build.js" }, sut.PreviewReview!.Operations.Select(operation => operation.RemotePath));
            Assert.False(sut.PreviewPlan!.Context!.CoversAllGitChanges);
            Assert.True((await sut.ExecuteAsync(root, CancellationToken.None)).Succeeded);
            Assert.Equal(2, transport.Uploads.Count);
            Assert.False(sut.LastBaselineAdvanced);
        }
        finally { Directory.Delete(root, true); }
    }

    [Fact]
    public async Task HistoryRetryPreservesTheOriginalHeadAndTargetPin()
    {
        var root = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            var path = Path.Combine(root, "a.txt");
            File.WriteAllText(path, "content");
            var target = new ServerProfile("prod", "Production", "example.test", 22, "user", "/public_html", ServerAuthenticationMode.SshKey, "key:prod");
            var queue = new DeploymentQueueViewModel();
            var planner = new DeploymentPlanner();
            var transport = new FakeTransport();
            var git = new ReviewGitStub(new GitRepositoryContext(root, "main", "newer"));
            var servers = new ServersViewModel(new FakeStore(target), transport);
            var sut = new DeploymentWorkspaceViewModel(queue, servers, new DeploymentDryRunViewModel(planner), planner, new DeploymentExecutor(transport), new FakeHistoryStore(), git);
            await sut.LoadServersAsync(CancellationToken.None);
            sut.PrepareRetry(new DeploymentHistoryEntry("failed", DateTimeOffset.UtcNow, target.Id, target.DisplayName, false,
                [new(new DeploymentOperation(DeploymentOperationKind.Upload, path, "/public_html/a.txt"), DeploymentItemStatus.Failed)],
                RepositoryPath: root, Branch: "main", FromHead: "old", ToHead: "old", ServerTargetFingerprint: ServerTargetIdentity.Fingerprint(target)), root);
            var pin = queue.HistoryContext!;
            Assert.Equal("old", pin.Range.ToHead);
            Assert.Equal(ServerTargetIdentity.Fingerprint(target), pin.TargetFingerprint);
            Assert.False(pin.Range.CanAdvanceBaseline);
            await Assert.ThrowsAsync<InvalidOperationException>(() => sut.RefreshPendingDryRunAsync(root, pin.Range, pin.TargetFingerprint, CancellationToken.None));
            Assert.Empty(transport.Uploads);
        }
        finally { Directory.Delete(root, true); }
    }

    [Fact]
    public async Task DirectHistoryChecksOnlyMappedSelectedHeadFilesAndRechecksLockedSnapshot()
    {
        var root = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(Path.Combine(root, "public"));
        Directory.CreateDirectory(Path.Combine(root, "docs"));
        try
        {
            var selected = Path.Combine(root, "public", "app.js");
            File.WriteAllText(selected, "committed");
            File.WriteAllText(Path.Combine(root, "docs", "notes.md"), "local edit");
            var target = new ServerProfile("target", "Target", "example.test", 22, "user", "/", ServerAuthenticationMode.SshKey, "key",
                PathMappings: [new("public", "/public_html")]);
            var planner = new DeploymentPlanner();
            var transport = new FakeTransport();
            var git = new ReviewGitStub(new GitRepositoryContext(root, "main", "target"))
            {
                Status = [new("unrelated.cs", GitChangeKind.Modified, null, true, true), new("docs/notes.md", GitChangeKind.Modified, null, false, true)],
                HeadClean = path => path == "public/app.js" && File.ReadAllText(selected) == "committed"
            };
            var servers = new ServersViewModel(new FakeStore(target), transport);
            var sut = new DeploymentWorkspaceViewModel(new DeploymentQueueViewModel(), servers, new DeploymentDryRunViewModel(planner), planner, new DeploymentExecutor(transport), new FakeHistoryStore(), git);
            await sut.LoadServersAsync(CancellationToken.None);
            var selection = new HistoryDeploymentPreview(git.Context, [new("public/app.js", GitChangeKind.Modified), new("docs/notes.md", GitChangeKind.Modified)], 1, true);
            var firstCheck = true;
            git.HeadClean = file =>
            {
                if (firstCheck) { firstCheck = false; File.WriteAllText(selected, "changed during review"); return true; }
                return File.ReadAllText(selected) == "committed";
            };
            await Assert.ThrowsAsync<InvalidOperationException>(() => sut.PrepareDirectUploadAsync(selection, target, CancellationToken.None));
            Assert.Empty(transport.Uploads);
            File.WriteAllText(selected, "committed");
            git.HeadClean = file => file == "public/app.js" && File.ReadAllText(selected) == "committed";
            var direct = await sut.PrepareDirectUploadAsync(selection, target, CancellationToken.None);
            Assert.Equal(1, direct.PreviewReview!.UploadCount);
            Assert.Equal(1, direct.PreviewReview.SkipCount);
            Assert.True(direct.PreviewPlan!.Context!.VerifySelectedHeadFilesOnly);
            Assert.False(direct.PreviewPlan.Context.CoversAllGitChanges);
            sut.AdoptDirectUpload(direct, false);
            var result = await sut.ExecuteAsync(root, CancellationToken.None);
            Assert.Equal(1, result.UploadedCount);
            Assert.Single(transport.Uploads);
            Assert.False(sut.LastBaselineAdvanced);
            sut.Queue.Clear();
            git.Status = [new("public/app.js", GitChangeKind.Modified, null, true, false)];
            var staged = await Assert.ThrowsAsync<InvalidOperationException>(() => sut.PrepareDirectUploadAsync(selection, target, CancellationToken.None));
            Assert.Contains("public/app.js", staged.Message);
            git.Status = [new("other.js", GitChangeKind.Renamed, "public/app.js", false, true)];
            await Assert.ThrowsAsync<InvalidOperationException>(() => sut.PrepareDirectUploadAsync(selection, target, CancellationToken.None));
            git.Status = [];
            direct = await sut.PrepareDirectUploadAsync(selection, target, CancellationToken.None);
            sut.AdoptDirectUpload(direct, false);
            File.WriteAllText(selected, "changed after review");
            await Assert.ThrowsAsync<InvalidOperationException>(() => sut.ExecuteAsync(root, CancellationToken.None));
            Assert.Single(transport.Uploads);
            // Ordinary queue review remains strict when it includes unrelated dirty tracked files.
            File.WriteAllText(selected, "committed");
            git.Status = [new("unrelated.cs", GitChangeKind.Modified, null, false, true)];
            var pin = sut.Queue.HistoryContext!;
            await Assert.ThrowsAsync<InvalidOperationException>(() => sut.RefreshPendingDryRunAsync(root, pin.Range, pin.TargetFingerprint, CancellationToken.None));
            Assert.Single(transport.Uploads);
        }
        finally { Directory.Delete(root, true); }
    }

    [Fact]
    public async Task DirectHistoryUploadsMappedFilesAndReportsProtectedEnvWithoutReadingOrTransferringIt()
    {
        var root=Path.Combine(Path.GetTempPath(),Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            File.WriteAllText(Path.Combine(root,"app.php"),"committed");
            File.WriteAllText(Path.Combine(root,".env.example"),"SAMPLE=value");
            File.WriteAllText(Path.Combine(root,".env"),"PRIVATE=test");
            var target=new ServerProfile("target","Target","example.test",22,"user","/",ServerAuthenticationMode.SshKey,"key",
                PathMappings:[new(".","/core")]);
            var planner=new DeploymentPlanner();
            var transport=new FakeTransport();
            var git=new ReviewGitStub(new GitRepositoryContext(root,"master","target"))
            {
                Status=[new(".env.example",GitChangeKind.Modified,null,false,true)],
                HeadClean=file=>file=="app.php"
            };
            var servers=new ServersViewModel(new FakeStore(target),transport);
            var history=new FakeHistoryStore();
            var sut=new DeploymentWorkspaceViewModel(new DeploymentQueueViewModel(),servers,new DeploymentDryRunViewModel(planner),planner,new DeploymentExecutor(transport),history,git);
            await sut.LoadServersAsync(CancellationToken.None);
            var direct=await sut.PrepareDirectUploadAsync(new HistoryDeploymentPreview(git.Context,[new("app.php",GitChangeKind.Modified),new(".env.example",GitChangeKind.Modified),new(".env",GitChangeKind.Modified)],1,true),target,CancellationToken.None);
            Assert.True(direct.CanDeploy);
            Assert.Equal(1,direct.PreviewReview!.UploadCount);
            Assert.Equal(2,direct.PreviewReview.SkipCount);
            Assert.All(direct.PreviewReview.SkippedOperations, op=>Assert.Contains("Protected local path",op.SkipReason!));
            sut.AdoptDirectUpload(direct,false);
            var result=await sut.ExecuteAsync(root,CancellationToken.None);
            Assert.Equal(1,result.UploadedCount);
            Assert.Equal(2,result.SkippedCount);
            Assert.Equal("/core/app.php",Assert.Single(transport.Uploads).RemotePath);
            Assert.False(sut.LastBaselineAdvanced);
            var entry=Assert.Single(await history.LoadAsync(CancellationToken.None));
            Assert.Equal(2,entry.SkippedCount);
            Assert.False(entry.BaselineAdvanced);
            Assert.Contains(entry.Items,x=>x.Status==DeploymentItemStatus.Skipped&&x.Error!.Contains(".env.example"));
        }
        finally { Directory.Delete(root,true); }
    }

    [Fact]
    public async Task ProjectRulesApplyToDirectCommitManualAndAdvancedQueueAndInvalidateStaleReview()
    {
        var root=Path.Combine(Path.GetTempPath(),$"rgd-excluded-queue-{Guid.NewGuid():N}");
        Directory.CreateDirectory(Path.Combine(root,"docs"));
        Directory.CreateDirectory(Path.Combine(root,"docs2"));
        try
        {
            File.WriteAllText(Path.Combine(root,"docs","test.md"),"excluded");
            File.WriteAllText(Path.Combine(root,"docs2","app.php"),"deployable");
            var target=new ServerProfile("target","Target","example.test",22,"user","/",ServerAuthenticationMode.SshKey,"key",PathMappings:[new(".","/site")]);
            var planner=new DeploymentPlanner();var transport=new FakeTransport();var history=new FakeHistoryStore();
            var git=new ReviewGitStub(new GitRepositoryContext(root,"master","target")){Status=[new("docs/test.md",GitChangeKind.Modified,null,false,true)],HeadClean=path=>path=="docs2/app.php"};
            var sut=new DeploymentWorkspaceViewModel(new DeploymentQueueViewModel(),new ServersViewModel(new FakeStore(target),transport),new DeploymentDryRunViewModel(planner),planner,new DeploymentExecutor(transport),history,git);
            await sut.LoadServersAsync(CancellationToken.None);sut.ConfigureProjectExclusions(["docs"]);
            var direct=await sut.PrepareDirectUploadAsync(new HistoryDeploymentPreview(git.Context,[new("docs/test.md",GitChangeKind.Modified),new("docs2/app.php",GitChangeKind.Modified)],1,true),target,CancellationToken.None);
            Assert.Equal(1,direct.PreviewReview!.UploadCount);Assert.True(Assert.Single(direct.PreviewReview.SkippedOperations).ProjectExcluded);
            var result=await sut.ExecuteQuickDirectUploadAsync(direct,root,false,CancellationToken.None);
            Assert.True(result.Succeeded);Assert.Equal("/site/docs2/app.php",Assert.Single(transport.Uploads).RemotePath);
            Assert.Contains((await history.LoadAsync(CancellationToken.None)).Single().Items,x=>x.Operation.ProjectExcluded&&x.Status==DeploymentItemStatus.Skipped);
            var manual=await sut.PrepareProjectFilesUploadAsync(root,["docs/test.md"],target,CancellationToken.None);
            result=await sut.ExecuteProjectFilesUploadAsync(manual,root,false,CancellationToken.None);
            Assert.False(result.Succeeded);Assert.Equal(1,result.SkippedCount);Assert.Single(transport.Uploads);
            sut.Queue.AddProjectFiles(root,["docs/test.md","docs2/app.php"]);sut.RefreshDryRunPreview(root);
            Assert.Equal(1,sut.PreviewReview!.UploadCount);
            sut.ConfigureProjectExclusions(["docs","docs2"]);Assert.Null(sut.PreviewReview);
            await Assert.ThrowsAsync<InvalidOperationException>(()=>sut.ExecuteQuickDirectUploadAsync(direct,root,false,CancellationToken.None));
            sut.RefreshDryRunPreview(root);
            result=await sut.ExecuteAsync(root,CancellationToken.None);
            Assert.Equal(2,result.SkippedCount);Assert.Single(transport.Uploads);
        }
        finally{Directory.Delete(root,true);}
    }

    [Fact]
    public async Task ManualDeploymentRecordsItsRepositoryAndDoesNotAdvanceBaseline()
    {
        var root = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            var file = Path.Combine(root, "file.txt");
            File.WriteAllText(file, "content");
            var target = new ServerProfile("same", "Shared host", "example.test", 22, "user", "/site", ServerAuthenticationMode.SshKey, "key");
            var transport = new FakeTransport();
            var history = new FakeHistoryStore();
            var planner = new DeploymentPlanner();
            var queue = new DeploymentQueueViewModel();
            var sut = new DeploymentWorkspaceViewModel(queue, new ServersViewModel(new FakeStore(target), transport), new DeploymentDryRunViewModel(planner), planner, new DeploymentExecutor(transport), history);
            await sut.LoadServersAsync(CancellationToken.None);
            queue.AddRepositoryPath(root, "file.txt", generated: false);
            sut.RefreshDryRunPreview(root);
            Assert.True((await sut.ExecuteAsync(root, CancellationToken.None)).Succeeded);
            var record = Assert.Single(await history.LoadAsync(CancellationToken.None));
            Assert.Equal(root, record.RepositoryPath);
            Assert.False(record.BaselineAdvanced);
        }
        finally { Directory.Delete(root, true); }
    }

    [Fact]
    public async Task RetryRejectsAnExplicitlyDifferentRepositoryEvenWithNestedPaths()
    {
        var root = Path.Combine(Path.GetTempPath(), "raaya-history-parent");
        var nested = Path.Combine(root, "child");
        var target = new ServerProfile("same", "Shared host", "example.test", 22, "user", "/site", ServerAuthenticationMode.SshKey, "key");
        var transport = new FakeTransport();
        var sut = CreateSut(new DeploymentQueueViewModel(), new ServersViewModel(new FakeStore(target), transport), transport);
        await sut.LoadServersAsync(CancellationToken.None);
        var entry = new DeploymentHistoryEntry("child-run", DateTimeOffset.UtcNow, target.Id, target.DisplayName, false,
            [new(new DeploymentOperation(DeploymentOperationKind.Upload, Path.Combine(nested, "file.txt"), "/site/file.txt"), DeploymentItemStatus.Failed)], RepositoryPath: nested);
        Assert.Throws<InvalidOperationException>(() => sut.PrepareRetry(entry, root));
        Assert.Empty(sut.Queue.Items);
    }

    private sealed class ReviewGitStub(GitRepositoryContext context) : IGitRepositoryService
    {
        public GitRepositoryContext Context {get;set;}=context;
        public IReadOnlyList<GitWorkingTreeChange> Status { get; set; } = [];
        public Func<string, bool> HeadClean { get; set; } = _ => true;
        public Task<bool> IsSelectedHeadFileCleanAsync(string path,string sha,string file,CancellationToken token)=>Task.FromResult(HeadClean(file));
        public Task<GitRepositoryContext> GetContextAsync(string path,CancellationToken token)=>Task.FromResult(Context);
        public Task<IReadOnlyList<GitWorkingTreeChange>> GetWorkingTreeChangesAsync(string path,CancellationToken token)=>Task.FromResult(Status);
        public Task<IReadOnlyList<GitChange>> GetChangesSinceAsync(string path,GitComparisonRequest request,CancellationToken token)=>Task.FromResult<IReadOnlyList<GitChange>>([]);
        public Task<string> GetDiffAsync(string path,string file,string? baseRef,CancellationToken token)=>Task.FromResult(string.Empty);
        public Task<string> GetDiffAsync(string path,string file,string? baseRef,long max,CancellationToken token)=>Task.FromResult(string.Empty);
    }

    private static DeploymentWorkspaceViewModel CreateSut(DeploymentQueueViewModel queue, ServersViewModel servers, IRemoteTransport transport)
    {
        var planner = new DeploymentPlanner();
        return new DeploymentWorkspaceViewModel(queue, servers, new DeploymentDryRunViewModel(planner), planner, new DeploymentExecutor(transport), new FakeHistoryStore());
    }

    private sealed class FakeStore(params ServerProfile[] profiles) : IServerProfileStore
    {
        private readonly List<ServerProfile> _profiles = [.. profiles];
        public Task<IReadOnlyList<ServerProfile>> LoadAsync(CancellationToken cancellationToken) => Task.FromResult<IReadOnlyList<ServerProfile>>(_profiles);
        public Task UpsertAsync(ServerProfile profile, CancellationToken cancellationToken) { _profiles.RemoveAll(x => x.Id == profile.Id); _profiles.Add(profile); return Task.CompletedTask; }
        public Task DeleteAsync(string id, CancellationToken cancellationToken) { _profiles.RemoveAll(x => x.Id == id); return Task.CompletedTask; }
    }

    private sealed class FakeHistoryStore : IDeploymentHistoryStore
    {
        private readonly List<DeploymentHistoryEntry> _entries = [];
        public Task<IReadOnlyList<DeploymentHistoryEntry>> LoadAsync(CancellationToken cancellationToken) => Task.FromResult<IReadOnlyList<DeploymentHistoryEntry>>(_entries);
        public Task AppendAsync(DeploymentHistoryEntry entry, CancellationToken cancellationToken) { _entries.Add(entry); return Task.CompletedTask; }
    }

    private sealed class FakeTransport : IRemoteTransport
    {
        public Action? AfterUpload { get; init; }
        public List<(string LocalPath, string RemotePath)> Uploads { get; } = [];
        public Task TestConnectionAsync(ServerProfile profile, CancellationToken cancellationToken) => Task.CompletedTask;
        public Task<IReadOnlyList<string>> ListAsync(ServerProfile profile, string remotePath, CancellationToken cancellationToken) => Task.FromResult<IReadOnlyList<string>>([]);
        public Task UploadAsync(ServerProfile profile, string localPath, string remotePath, CancellationToken cancellationToken) { Uploads.Add((localPath, remotePath)); AfterUpload?.Invoke(); return Task.CompletedTask; }
        public Task DeleteAsync(ServerProfile profile, string remotePath, CancellationToken cancellationToken) => Task.CompletedTask;
    }
}

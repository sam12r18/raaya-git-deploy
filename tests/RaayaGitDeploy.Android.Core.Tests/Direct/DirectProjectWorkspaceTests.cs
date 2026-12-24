using RaayaGitDeploy.Android.Core.Direct;
namespace RaayaGitDeploy.Android.Core.Tests.Direct;

public sealed class DirectProjectWorkspaceTests
{
    [Fact]
    public async Task PersistsBoundProjectAndFetchedVersusPulledSnapshotWithoutSecrets()
    {
        var path = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N"), "projects.json");
        try {
            var store = new DirectProjectWorkspace(path);
            var project = DirectProject.Create("بهار ادب","sam12r18/bahareadab","master","target-1","sam12r18");
            await store.SaveAsync(project, TestContext.Current.CancellationToken);
            var fetched = project.WithFetched(new string('a',40));
            await store.SaveAsync(fetched, TestContext.Current.CancellationToken);
            var reopened = Assert.Single(await new DirectProjectWorkspace(path).LoadAsync(TestContext.Current.CancellationToken));
            Assert.Equal("target-1", reopened.ProfileId);
            Assert.Equal(new string('a',40), reopened.FetchedHead);
            Assert.Null(reopened.PulledHead);
            var pulled = reopened.WithPulled();
            await store.SaveAsync(pulled,TestContext.Current.CancellationToken);
            Assert.Equal(new string('a',40), Assert.Single(await store.LoadAsync(TestContext.Current.CancellationToken)).PulledHead);
            Assert.DoesNotContain("token", await File.ReadAllTextAsync(path,TestContext.Current.CancellationToken),StringComparison.OrdinalIgnoreCase);
        } finally { if (Directory.Exists(Path.GetDirectoryName(path))) Directory.Delete(Path.GetDirectoryName(path)!,true); }
    }

    [Fact]
    public void PublicationEvidenceIsBoundToTargetAndInvalidatedByBranchSwitch()
    {
        var commit = new string('b',40);
        var project = DirectProject.Create("P","owner/repo","main","target","owner")
            .WithFetched(commit,3).WithPulled().WithPublication(commit,
                new(DirectPublicationState.Published,1,0,0,0,"target-fingerprint",DateTimeOffset.UtcNow));
        Assert.Equal(0,project.FetchedAheadCount);
        Assert.Equal(DirectPublicationState.Published,project.PublicationFor(commit,"target-fingerprint")!.State);
        Assert.Null(project.PublicationFor(commit,"other-target"));
        Assert.Null(project.SwitchBranch("develop").PublicationFor(commit,"target-fingerprint"));
    }

    [Fact]
    public void BranchSwitchCannotReusePreviousPulledSnapshot()
    {
        var project = DirectProject.Create("Project","owner/repo","main","target","owner")
            .WithFetched(new string('a',40)).WithPulled().SwitchBranch("develop");
        Assert.Equal("develop",project.Branch);
        Assert.Null(project.FetchedHead);
        Assert.Null(project.PulledHead);
        Assert.Throws<InvalidOperationException>(()=>{ _ = project.WithPulled(); });
    }
    [Fact]
    public async Task Project_exclusions_roundtrip_and_clear_obsolete_publication_evidence()
    {
        var path = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N"), "projects.json");
        var ct=TestContext.Current.CancellationToken;
        try {
            var sha = new string('b',40);
            var project=DirectProject.Create("P","owner/repo","main","target","owner")
                .WithPublication(sha,new(DirectPublicationState.Published,1,0,0,0,"target-fingerprint",DateTimeOffset.UtcNow));
            project=project.WithExcludedPaths(["docs/","tests","DOCS"]);
            Assert.Null(project.PublicationFor(sha,"target-fingerprint"));
            Assert.Equal(["docs","tests"],project.ExcludedPaths);
            await new DirectProjectWorkspace(path).SaveAsync(project,ct);
            var reopened=Assert.Single(await new DirectProjectWorkspace(path).LoadAsync(ct));
            Assert.Equal(["docs","tests"],reopened.ExcludedPaths);
            Assert.Throws<ArgumentException>(()=>reopened.WithExcludedPaths(["../secret"]));
        } finally { if (Directory.Exists(Path.GetDirectoryName(path))) Directory.Delete(Path.GetDirectoryName(path)!,true); }
    }
}


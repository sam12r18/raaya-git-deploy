using RaayaGitDeploy.App.Views;
using RaayaGitDeploy.Infrastructure.GitCli;

namespace RaayaGitDeploy.Infrastructure.Tests.GitCli;

public sealed class CommitPublicationBadgePresentationTests
{
    private static readonly string OldHead = new('a', 40);
    private static readonly string NewHead = new('b', 40);
    private static CommitPublicationResult Published() => new(
        CommitPublicationState.Published, 1, 0, 0, 0, "fixture-target", DateTimeOffset.UtcNow, ComparedHead: OldHead);

    [Fact]
    public void FreshAndHistoricalExactMatchesStayPublished()
    {
        var fresh = CommitPublicationBadgePresentation.Create(Published(), OldHead);
        Assert.Equal(CommitPublicationState.Published, fresh.StyleState);
        Assert.Equal("Published · checked", fresh.Label);
        Assert.False(fresh.IsStale);

        var afterPull = CommitPublicationBadgePresentation.Create(Published(), NewHead);
        Assert.Equal(CommitPublicationState.Published, afterPull.StyleState);
        Assert.False(afterPull.IsStale);
    }

    [Fact]
    public void PublishedEvidenceInvalidatedByPullRetainsGreenStateAndHonestStaleLabel()
    {
        var evidence = Published() with { InvalidatedAt = DateTimeOffset.UtcNow };
        var badge = CommitPublicationBadgePresentation.Create(evidence, NewHead);

        Assert.Equal(CommitPublicationState.Published, badge.StyleState);
        Assert.Equal("Published · stale", badge.Label);
        Assert.True(badge.IsStale);
    }

    [Fact]
    public void NewerVersionEvidenceKeepsGreenButRemainsHeadDependent()
    {
        var badge = CommitPublicationBadgePresentation.Create(Published() with { Superseded = 1 }, NewHead);

        Assert.Equal(CommitPublicationState.Published, badge.StyleState);
        Assert.Equal("Published · newer · stale", badge.Label);
        Assert.True(badge.IsStale);
    }

    [Fact]
    public void StaleNegativeEvidenceAndUnknownCommitAreNotMadeGreen()
    {
        var negative = CommitPublicationBadgePresentation.Create(Published() with { State = CommitPublicationState.NotPublished }, NewHead);
        Assert.True(negative.IsStale);
        Assert.Equal(CommitPublicationState.Unknown, negative.StyleState);
        Assert.Equal("Not published · stale", negative.Label);

        var unknown = CommitPublicationBadgePresentation.Create(null, NewHead);
        Assert.Equal(CommitPublicationState.Unknown, unknown.StyleState);
        Assert.Equal("Unknown", unknown.Label);
        Assert.False(unknown.IsStale);
    }
}

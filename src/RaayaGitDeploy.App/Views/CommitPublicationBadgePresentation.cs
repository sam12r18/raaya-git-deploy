using RaayaGitDeploy.Infrastructure.GitCli;

namespace RaayaGitDeploy.App.Views;

/// <summary>Presentation only: last known evidence keeps its published color even if it needs rechecking.</summary>
public sealed record CommitPublicationBadgePresentation(string Label, CommitPublicationState StyleState, bool IsStale)
{
    public static CommitPublicationBadgePresentation Create(CommitPublicationResult? result, string? headSha, DesktopManualPublication? manual=null)
    {
        // A later conclusive observation wins. Manual declarations never replace stored host evidence.
        if(manual is not null && (result is null || result.State==CommitPublicationState.Unknown || manual.DeclaredAt>=result.CheckedAt))
            return new("Published · manual", CommitPublicationState.Published, false);
        var state = result?.State ?? CommitPublicationState.Unknown;
        // Exact historical matches are immutable evidence. Newer/checkout matches,
        // negatives and partial matches depend on the compared HEAD.
        var dependsOnHead = result is not null && (result.Superseded > 0 || result.CheckoutMatches > 0 ||
            state is CommitPublicationState.NotPublished or CommitPublicationState.Partial);
        var stale = result is not null && (result.InvalidatedAt.HasValue || result.ComparedHead is null ||
            (dependsOnHead && !string.Equals(result.ComparedHead, headSha, StringComparison.OrdinalIgnoreCase)));
        var label = state switch
        {
            CommitPublicationState.Published when result is { Superseded: > 0 } => "Published · newer",
            CommitPublicationState.Published => "Published",
            CommitPublicationState.Partial => "Partial",
            CommitPublicationState.NotPublished => "Not published",
            CommitPublicationState.Excluded => "Excluded",
            _ => "Unknown"
        };
        if (state != CommitPublicationState.Unknown) label += stale ? " · stale" : " · checked";
        // Green means previously verified published; the explicit stale suffix
        // and existing tooltip distinguish this from a current host check.
        var styleState = !stale || state == CommitPublicationState.Published ? state : CommitPublicationState.Unknown;
        return new(label, styleState, stale);
    }
}

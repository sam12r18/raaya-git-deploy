using System.Text;
using RaayaGitDeploy.Core.Deployment;

namespace RaayaGitDeploy.Presentation.Deployment;

/// <summary>
/// Produces the confirmation content shown immediately before a reviewed deployment.
/// Keeps transport details and credentials out of the review surface while making
/// destructive remote mutations explicit.
/// </summary>
public sealed record DeploymentReviewConfirmation(
    string Title,
    string Summary,
    string Detail,
    bool IsDestructive,
    string PrimaryActionText)
{
    public static DeploymentReviewConfirmation From(DeploymentReviewSnapshot review)
    {
        ArgumentNullException.ThrowIfNull(review);

        var summary = $"{review.UploadCount} upload(s), {review.DeleteCount} delete(s), {review.SkipCount} skipped → {review.ServerProfileName} ({review.RemoteRoot})";
        var detail = new StringBuilder()
            .AppendLine($"Target: {review.ServerProfileName}")
            .AppendLine($"Remote root: {review.RemoteRoot}")
            .AppendLine($"Uploads: {review.UploadCount}")
            .AppendLine($"Deletes: {review.DeleteCount}")
            .AppendLine($"Skipped: {review.SkipCount}");

        if (review.Context is { } git)
        {
            detail.AppendLine($"Git: {git.Branch} • {git.FromHead} → {git.ToHead}");
            detail.AppendLine(git.CoversAllGitChanges ? "All pending Git paths are included. Baseline advances only after complete success." : "Partial Git selection: the deployed baseline will not advance.");
        }

        if (review.SkipCount > 0)
        {
            detail.AppendLine().AppendLine("These files will NOT be transferred:");
            foreach (var operation in review.SkippedOperations)
                detail.Append("• ").Append(operation.LocalPath).Append(" — ").AppendLine(operation.SkipReason);
            detail.AppendLine("The deployed baseline will not advance.");
        }
        if (review.DeferredDeletePaths.Count > 0)
        {
            detail.AppendLine().AppendLine("These deletes will be deferred because other paths are unmapped:");
            foreach (var path in review.DeferredDeletePaths) detail.Append("• ").AppendLine(path);
        }
        if (review.RequiresExplicitConfirmation)
        {
            detail.AppendLine().AppendLine("Remote paths that will be deleted:");
            foreach (var path in review.DestructiveRemotePaths)
                detail.Append("• ").AppendLine(path);
        }

        return new DeploymentReviewConfirmation(
            review.RequiresExplicitConfirmation ? "Confirm destructive deployment" : "Confirm deployment",
            summary,
            detail.ToString().TrimEnd(),
            review.RequiresExplicitConfirmation,
            review.RequiresExplicitConfirmation ? "Deploy and delete" : review.UploadCount == 0 && review.SkipCount > 0 ? "Record skipped files" : "Deploy");
    }
}

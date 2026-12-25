using RaayaGitDeploy.Core.Deployment;

namespace RaayaGitDeploy.Android.Core.Direct;

public sealed record DirectDeploymentRow(string Path, string Change, string? BlobSha, long Size, string? RemotePath, string? SkipReason);
public sealed record DirectCommitExpectedFiles(string CommitSha,IReadOnlyList<DirectDeploymentRow> Rows);
public sealed record DirectDeploymentPreview(string Repository, string Branch, string BaseSha, string HeadSha,
    string ProfileId, string TargetLabel, ServerTransportKind Transport, string TargetFingerprint, string CredentialReference, bool CanAdvanceBaseline, IReadOnlyList<DirectDeploymentRow> Rows, IReadOnlyList<string>? SelectedCommitShas = null,IReadOnlyList<DirectCommitExpectedFiles>? CommitFiles = null);

public enum DirectPublicationState { Unknown, Published, Partial, NotPublished }
public enum DirectPublicationIssue { None, NoEligibleFiles, Unverifiable, Timeout, Certificate, Access, ReadFailed, TransferIncomplete }
public sealed record DirectPublicationResult(DirectPublicationState State,int Matched,int Different,int Skipped,int Uncertain,
    string TargetFingerprint,DateTimeOffset CheckedAt,DirectPublicationIssue Issue=DirectPublicationIssue.None,
    RemoteTlsFailureReason? TlsFailureReason=null);

/// <summary>Staged, explicitly reviewed uploads from immutable GitHub objects. Deletion is intentionally unsupported.</summary>
public sealed class DirectDeploymentService(IDirectGitSource git, IServerProfileStore profiles, IRemoteTransport transport,
    IDeploymentHistoryStore history, string stagingRoot, IReadOnlyList<string>? excludedPaths = null,string? projectId = null)
{
    public const long MaxBlobBytes = 20 * 1024 * 1024;
    public const long MaxBatchBytes = 150 * 1024 * 1024;
    public const int MaxPreviewRows = 2000;
    public const int MaxSelectedFiles = 500;
    private DirectDeploymentPreview? _current;
    private readonly IReadOnlyList<string> _excludedPaths=ProjectPathExclusions.Normalize(excludedPaths);

    private string? Rejection(string path) => PathRejection(path) ??
        (ProjectPathExclusions.Match(_excludedPaths,path) is string rule ? ProjectPathExclusions.Reason(rule) : null);


    public async Task<DirectDeploymentPreview> PreviewAsync(string repository, string branch, string baseSha, string headSha,
        string profileId, CancellationToken ct)
    {
        _current = null;
        if(profiles is DirectProjectTargetStore scope)scope.RequireScope(repository,branch,headSha,projectId);
        var profile = await ProfileAsync(profileId, ct).ConfigureAwait(false);
        await RequireHeadAsync(repository, branch, headSha, ct).ConfigureAwait(false);
        if (!await git.IsAncestorAsync(repository, baseSha, headSha, ct).ConfigureAwait(false))
            throw new InvalidOperationException("The selected base is not an ancestor of the reviewed HEAD.");
        var before = (await git.GetTreeAsync(repository, baseSha, ct).ConfigureAwait(false)).ToDictionary(x => x.Path, StringComparer.Ordinal);
        var after = (await git.GetTreeAsync(repository, headSha, ct).ConfigureAwait(false)).ToDictionary(x => x.Path, StringComparer.Ordinal);
        var mappings = DeploymentPathMappings.Normalize(profile.PathMappings ?? [new(".", profile.RemoteRoot)], profile.RemoteRoot);
        if (mappings.Count == 0) mappings = DeploymentPathMappings.Normalize([new(".", profile.RemoteRoot)], profile.RemoteRoot);
        var rows = new List<DirectDeploymentRow>();
        var destinations = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var path in before.Keys.Union(after.Keys, StringComparer.Ordinal).Order(StringComparer.Ordinal))
        {
            before.TryGetValue(path, out var old);
            after.TryGetValue(path, out var item);
            if (old is not null && item is not null && old.Sha == item.Sha && old.Mode == item.Mode) continue;
            var change = old is null ? "added" : item is null ? "removed" : "modified";
            var reason = Rejection(path);
            if (reason is null && item is null) reason = "Removed in Git; mobile does not delete remote files.";
            if (reason is null && item!.Mode != "100644") reason = "Symlink, submodule, executable-mode or unsupported Git object.";
            if (reason is null && (item!.Size < 0 || item.Size > MaxBlobBytes)) reason = "File exceeds mobile staging limit.";
            var remotePath = reason is null ? DeploymentPathMappings.TryResolve(mappings, path) : null;
            if (reason is null && remotePath is null) reason = "No matching destination mapping.";
            if (remotePath is not null && !destinations.Add(remotePath)) throw new InvalidOperationException("Two Git paths map to the same remote file.");
            rows.Add(new(path, change, item?.Sha, item?.Size ?? 0, remotePath, reason));
            if (rows.Count > MaxPreviewRows) throw new InvalidOperationException("Too many changed paths for a single mobile preview.");
        }

        var fingerprint = ServerTargetIdentity.Fingerprint(profile);
        var baseline = (await history.LoadAsync(ct).ConfigureAwait(false)).FirstOrDefault(run => run.BaselineAdvanced && run.Succeeded
            && run.ProjectId == projectId && run.ServerProfileId == profile.Id && run.ServerTargetFingerprint == fingerprint
            && run.RepositoryPath == "github:" + repository && run.Branch == branch && run.ToHead is not null);
        var baselineEligible = baseline?.ToHead is null || string.Equals(baseline.ToHead, baseSha, StringComparison.OrdinalIgnoreCase);
        return _current = new(repository, branch, baseSha, headSha, profile.Id,
            $"{profile.DisplayName} • {profile.Transport} {profile.Host}:{profile.Port} • {profile.Username} • {profile.RemoteRoot}",
            profile.Transport, fingerprint, profile.KeyReference, baselineEligible, rows.AsReadOnly());
    }

    /// <summary>Plan arbitrary selected commits from the exact pulled history. Never include a path from an unselected commit.</summary>
    public async Task<DirectDeploymentPreview> PreviewCommitsAsync(string repository, string branch, string pulledHead,
        IReadOnlyList<string> selectedCommits, string profileId, CancellationToken ct)
    {
        _current=null;
        return _current=await BuildCommitPreviewAsync(repository,branch,pulledHead,selectedCommits,profileId,true,ct).ConfigureAwait(false);
    }

    private async Task<DirectDeploymentPreview> BuildCommitPreviewAsync(string repository,string branch,string pulledHead,
        IReadOnlyList<string> selectedCommits,string profileId,bool requireCurrentHead,CancellationToken ct)
    {
        if(profiles is DirectProjectTargetStore scope)scope.RequireScope(repository,branch,pulledHead,projectId);
        if (git is not IDirectCommitSource commitSource)
            throw new InvalidOperationException("Commit metadata is unavailable.");
        var selected = selectedCommits.ToHashSet(StringComparer.OrdinalIgnoreCase);
        if (selected.Count == 0 || selected.Count != selectedCommits.Count || selected.Count > DirectCommitHistory.MaxSelected)
            throw new InvalidOperationException("Select between one and thirty unique commits.");
        var profile = await ProfileAsync(profileId, ct).ConfigureAwait(false);
        if(requireCurrentHead)await RequireHeadAsync(repository,branch,pulledHead,ct).ConfigureAwait(false);
        var ordered = await DirectCommitHistory.FindSelectedAsync(commitSource,repository,pulledHead,selected,ct).ConfigureAwait(false);
        var mappings = DeploymentPathMappings.Normalize(profile.PathMappings ?? [new(".",profile.RemoteRoot)],profile.RemoteRoot);
        if (mappings.Count == 0) mappings = DeploymentPathMappings.Normalize([new(".",profile.RemoteRoot)],profile.RemoteRoot);
        var rows = new Dictionary<string,DirectDeploymentRow>(StringComparer.Ordinal);
        var expected=new List<DirectCommitExpectedFiles>();
        var destinations = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var commit in ordered)
        {
            ct.ThrowIfCancellationRequested();
            var changed = await commitSource.GetCommitFilesAsync(repository,commit.Sha,ct).ConfigureAwait(false);
            if (!changed.IsComplete || !string.Equals(changed.CommitSha,commit.Sha,StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException("Commit file list is incomplete.");
            var tree = (await git.GetTreeAsync(repository,commit.Sha,ct).ConfigureAwait(false)).ToDictionary(x=>x.Path,StringComparer.Ordinal);
            var commitRows=new List<DirectDeploymentRow>();
            foreach (var file in changed.Files)
            {
                if (file.Status == "renamed" && !string.IsNullOrEmpty(file.PreviousPath))
                {
                    var removed=new DirectDeploymentRow(file.PreviousPath,"removed",null,0,null,"Renamed in Git; mobile does not delete remote files.");
                    rows.TryAdd(file.PreviousPath,removed);
                    commitRows.Add(removed);
                }
                tree.TryGetValue(file.Path,out var item);
                var reason = Rejection(file.Path);
                if (reason is null && file.Status == "removed") reason = "Removed in Git; mobile does not delete remote files.";
                if (reason is null && item is null) throw new InvalidOperationException("Git change is missing from its commit tree.");
                if (reason is null && item!.Mode != "100644") reason = "Symlink, submodule, executable-mode or unsupported Git object.";
                if (reason is null && (item!.Size < 0 || item.Size > MaxBlobBytes)) reason = "File exceeds mobile staging limit.";
                var remote = reason is null ? DeploymentPathMappings.TryResolve(mappings,file.Path) : null;
                if (reason is null && remote is null) reason = "No matching destination mapping.";
                var row=new DirectDeploymentRow(file.Path,file.Status,item?.Sha,item?.Size??0,remote,reason);
                commitRows.Add(row);
                if(rows.ContainsKey(file.Path))continue;
                if (remote is not null && !destinations.Add(remote)) throw new InvalidOperationException("Two Git paths map to the same remote file.");
                rows.Add(file.Path,row);
                if (rows.Count > MaxPreviewRows) throw new InvalidOperationException("Too many changed paths for a single mobile preview.");
            }
            expected.Add(new(commit.Sha,commitRows.ToArray()));
        }
        var fingerprint = ServerTargetIdentity.Fingerprint(profile);
        return new(repository,branch,ordered[^1].Sha,pulledHead,profile.Id,
            $"{profile.DisplayName} • {profile.Transport} {profile.Host}:{profile.Port} • {profile.Username} • {profile.RemoteRoot}",
            profile.Transport,fingerprint,profile.KeyReference,false,rows.Values.OrderBy(row=>row.Path,StringComparer.Ordinal).ToArray(),ordered.Select(c=>c.Sha).ToArray(),expected.AsReadOnly());
    }

    public async Task<DirectPublicationResult> CompareCommitAsync(string repository,string branch,string pulledHead,string commit,
        string profileId,CancellationToken ct,IProgress<(int Completed,int Total)>? progress = null)
    {
        _current=null; // read-only comparison can never authorize an upload
        // Historical comparisons are anchored to the user's pulled immutable history.
        // An advanced remote branch invalidates an upload, not a read-only comparison.
        var preview = await BuildCommitPreviewAsync(repository,branch,pulledHead,[commit],profileId,false,ct).ConfigureAwait(false);
        var profile = await ExactProfileAsync(preview,ct).ConfigureAwait(false);
        var eligible = preview.Rows.Where(r=>r.SkipReason is null).ToArray();
        int matched=0,different=0,uncertain=0,skipped=preview.Rows.Count-eligible.Length;
        var issue=eligible.Length==0?DirectPublicationIssue.NoEligibleFiles:DirectPublicationIssue.None;
        RemoteTlsFailureReason? tlsFailureReason=null;
        if (transport is not IRemoteBlobReader reader)
            return new(DirectPublicationState.Unknown,0,0,skipped,eligible.Length,preview.TargetFingerprint,DateTimeOffset.UtcNow,DirectPublicationIssue.Unverifiable);
        foreach (var row in eligible)
        {
            ct.ThrowIfCancellationRequested();
            try {
                var response=await reader.ReadBlobAsync(profile,row.RemotePath!,row.Size,ct).ConfigureAwait(false);
                switch (response.Kind)
                {
                    case RemoteBlobReadKind.Content when response.Bytes is not null:
                        if (DirectGitBlob.Verify(row.BlobSha!,response.Bytes)) matched++; else different++;
                        break;
                    case RemoteBlobReadKind.Missing or RemoteBlobReadKind.DifferentSize: different++; break;
                    default: uncertain++;if(issue==DirectPublicationIssue.None)issue=DirectPublicationIssue.Unverifiable;break;
                }
            } catch (OperationCanceledException) when(ct.IsCancellationRequested) { throw; }
              catch (Exception ex) {
                uncertain++;
                if(issue==DirectPublicationIssue.None) {
                    issue=ex switch {
                    TimeoutException or OperationCanceledException=>DirectPublicationIssue.Timeout,
                    IRemoteTlsFailure=>DirectPublicationIssue.Certificate,
                    System.Security.Authentication.AuthenticationException=>DirectPublicationIssue.Certificate,
                    UnauthorizedAccessException=>DirectPublicationIssue.Access,
                    _=>DirectPublicationIssue.ReadFailed
                    };
                    if(issue==DirectPublicationIssue.Certificate)
                        tlsFailureReason=ex is IRemoteTlsFailure failure?failure.Reason:RemoteTlsFailureReason.HandshakeUnknown;
                }
              }
            progress?.Report((matched+different+uncertain,eligible.Length));
        }
        await ExactProfileAsync(preview,ct).ConfigureAwait(false);
        return new(StateFor(matched,different,uncertain),matched,different,skipped,uncertain,preview.TargetFingerprint,DateTimeOffset.UtcNow,issue,tlsFailureReason);
    }

    private static DirectPublicationState StateFor(int matched,int different,int uncertain) =>
        uncertain>0||matched+different==0?DirectPublicationState.Unknown:matched==0?DirectPublicationState.NotPublished:different==0?DirectPublicationState.Published:DirectPublicationState.Partial;

    /// <summary>Derive verified transfer evidence only from the reviewed immutable per-commit trees, never UI file caches.</summary>
    public static IReadOnlyDictionary<string,DirectPublicationResult> PublicationsFromTransfer(DirectDeploymentPreview plan,DeploymentResult transfer)
    {
        var actual=plan.Rows.ToDictionary(r=>r.Path,StringComparer.Ordinal);
        var sent=transfer.Items.Where(i=>i.Status==DeploymentItemStatus.Succeeded&&i.Operation.Kind==DeploymentOperationKind.Upload)
            .ToDictionary(i=>i.Operation.LocalPath,i=>i.Operation.RemotePath,StringComparer.Ordinal);
        var results=new Dictionary<string,DirectPublicationResult>(StringComparer.OrdinalIgnoreCase);
        foreach(var commit in plan.CommitFiles??[])
        {
            int matched=0,different=0,skipped=0,uncertain=0;
            foreach(var file in commit.Rows)
            {
                if(file.SkipReason is not null){skipped++;continue;}
                if(!actual.TryGetValue(file.Path,out var row)||row.SkipReason is not null||
                   !sent.TryGetValue(file.Path,out var remote)||remote!=file.RemotePath||string.IsNullOrEmpty(row.BlobSha)||string.IsNullOrEmpty(file.BlobSha)){uncertain++;continue;}
                if(string.Equals(row.BlobSha,file.BlobSha,StringComparison.OrdinalIgnoreCase))matched++;else different++;
            }
            var issue=uncertain>0?DirectPublicationIssue.TransferIncomplete:matched+different==0?DirectPublicationIssue.NoEligibleFiles:DirectPublicationIssue.None;
            results[commit.CommitSha]=new(StateFor(matched,different,uncertain),matched,different,skipped,uncertain,plan.TargetFingerprint,DateTimeOffset.UtcNow,issue);
        }
        return results;
    }

    public async Task<DeploymentResult> ExecuteAsync(DirectDeploymentPreview preview, IReadOnlyList<string> selected, bool confirmed,
        CancellationToken ct, IProgress<DeploymentTransferProgress>? progress = null)
    {
        if (!confirmed || !ReferenceEquals(preview, _current))
            throw new InvalidOperationException("Review and explicitly confirm a fresh preview first.");
        var chosen = selected.ToHashSet(StringComparer.Ordinal);
        if ((chosen.Count == 0 && (preview.SelectedCommitShas is null || preview.Rows.Any(r=>r.SkipReason is null))) || chosen.Count != selected.Count || chosen.Count > MaxSelectedFiles)
            throw new InvalidOperationException("Select at least one unique reviewed upload.");
        var eligible = preview.Rows.Where(row => row.SkipReason is null && chosen.Contains(row.Path)).ToArray();
        if (eligible.Length != chosen.Count || eligible.Sum(row => row.Size) > MaxBatchBytes)
            throw new InvalidOperationException("The selection includes an unreviewed path or exceeds the mobile batch limit.");

        if (!ReferenceEquals(Interlocked.CompareExchange(ref _current, null, preview), preview))
            throw new InvalidOperationException("The preview was already consumed. Review again.");
        await RequireHeadAsync(preview.Repository, preview.Branch, preview.HeadSha, ct).ConfigureAwait(false);
        var profile = await ExactProfileAsync(preview, ct).ConfigureAwait(false);
        var folder = Path.Combine(stagingRoot, Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(folder);
        var operations = new List<DeploymentOperation>();
        var localPaths = new Dictionary<string, string>(StringComparer.Ordinal);
        var started = DateTimeOffset.UtcNow;
        try
        {
            // Complete all GitHub reads and validation before the first FTP mutation.
            foreach (var row in preview.Rows)
            {
                ct.ThrowIfCancellationRequested();
                if (row.SkipReason is not null || !chosen.Contains(row.Path))
                {
                    operations.Add(new(DeploymentOperationKind.Skip, row.Path, "", row.SkipReason ?? "Not selected."));
                    continue;
                }

                var bytes = await git.ReadBlobAsync(preview.Repository, row.BlobSha!, row.Size, ct).ConfigureAwait(false);
                if (bytes.LongLength != row.Size || !DirectGitBlob.Verify(row.BlobSha!, bytes))
                    throw new InvalidOperationException("Staged bytes do not match the reviewed Git object.");
                var local = Path.Combine(folder, Guid.NewGuid().ToString("N"));
                await File.WriteAllBytesAsync(local, bytes, ct).ConfigureAwait(false);
                localPaths.Add(local, row.Path);
                operations.Add(new(DeploymentOperationKind.Upload, local, row.RemotePath!));
            }

            // Revalidate after staging; do not silently substitute newer branch content or target settings.
            await RequireHeadAsync(preview.Repository, preview.Branch, preview.HeadSha, ct).ConfigureAwait(false);
            profile = await ExactProfileAsync(preview, ct).ConfigureAwait(false);
            DeploymentResult raw;
            try
            {
                raw = await new DeploymentExecutor(transport).ExecuteAsync(profile, new(operations, false), ct, progress: progress).ConfigureAwait(false);
            }
            catch (Exception)
            {
                // A cancelled or interrupted transport can have written some files. Record uncertainty, never success.
                var uncertain = operations.Select(operation => new DeploymentItemResult(
                    WithRelativePath(operation, localPaths), operation.Kind == DeploymentOperationKind.Skip ? DeploymentItemStatus.Skipped : DeploymentItemStatus.Failed,
                    operation.Kind == DeploymentOperationKind.Skip ? operation.SkipReason : "Transfer interrupted; verify remote state.")).ToArray();
                await RecordAsync(preview, profile, new(uncertain, true), started).ConfigureAwait(false);
                throw;
            }

            var result = new DeploymentResult(raw.Items.Select(item => item with {
                Operation = WithRelativePath(item.Operation, localPaths),
                Error = item.Status == DeploymentItemStatus.Failed ? "Transfer failed; verify connection and remote file." : item.Error
            }).ToArray(), raw.Stopped);
            await RecordAsync(preview, profile, result, started).ConfigureAwait(false);
            return result;
        }
        finally
        {
            try { Directory.Delete(folder, recursive: true); }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }
    }

    private Task RecordAsync(DirectDeploymentPreview preview, ServerProfile profile, DeploymentResult result, DateTimeOffset started) =>
        history.AppendAsync(new DeploymentHistoryEntry(Guid.NewGuid().ToString("N"), started, profile.Id, profile.DisplayName,
            result.Succeeded, result.Items, "github:" + preview.Repository, preview.Branch, preview.BaseSha, preview.HeadSha,
            DateTimeOffset.UtcNow, ServerTargetFingerprint: preview.TargetFingerprint, BaselineAdvanced: result.Succeeded && preview.CanAdvanceBaseline, SelectedCommitShas: preview.SelectedCommitShas, ProjectId: projectId), CancellationToken.None);

    private static DeploymentOperation WithRelativePath(DeploymentOperation operation, Dictionary<string, string> paths) =>
        paths.TryGetValue(operation.LocalPath, out var path) ? operation with { LocalPath = path } : operation;

    private async Task<ServerProfile> ProfileAsync(string id, CancellationToken ct)
    {
        var selected = (await profiles.LoadAsync(ct).ConfigureAwait(false)).FirstOrDefault(p => p.Id == id)
            ?? throw new InvalidOperationException("Select a saved server profile.");
        if (selected.Transport is not (ServerTransportKind.Ftp or ServerTransportKind.Ftps or ServerTransportKind.Sftp))
            throw new InvalidOperationException("Unsupported mobile server transport.");
        return selected;
    }

    private async Task<ServerProfile> ExactProfileAsync(DirectDeploymentPreview preview, CancellationToken ct)
    {
        var current = await ProfileAsync(preview.ProfileId, ct).ConfigureAwait(false);
        if (current.KeyReference != preview.CredentialReference || ServerTargetIdentity.Fingerprint(current) != preview.TargetFingerprint)
            throw new InvalidOperationException("The server profile changed; review a new preview.");
        return current;
    }

    private async Task RequireHeadAsync(string repo, string branch, string sha, CancellationToken ct)
    {
        var current = (await git.GetBranchesAsync(repo, ct).ConfigureAwait(false)).FirstOrDefault(item => item.Name == branch);
        if (current is null || !string.Equals(current.HeadSha, sha, StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("The branch HEAD changed; refresh and review again.");
    }

    private static string? PathRejection(string path)
    {
        if (string.IsNullOrEmpty(path) || path.StartsWith('/') || path.Contains('\\') || path.Contains(':')
            || path.Split('/').Any(part => part is "" or "." or ".." || part.Any(char.IsControl)))
            return "Invalid repository path.";
        if (path.Split('/').Any(part => part.Equals(".git", StringComparison.OrdinalIgnoreCase)
            || part.Equals(".env", StringComparison.OrdinalIgnoreCase) || part.StartsWith(".env.", StringComparison.OrdinalIgnoreCase)))
            return "Protected repository path.";
        return null;
    }
}


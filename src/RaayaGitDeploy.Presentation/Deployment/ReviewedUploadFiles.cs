using System.Security.Cryptography;
using RaayaGitDeploy.Core.Deployment;

namespace RaayaGitDeploy.Presentation.Deployment;

/// <summary>
/// Captures the actual bytes reviewed by Dry Run. Acquires read-sharing handles to all
/// uploads before the first remote mutation; Windows denies concurrent writes/deletes
/// while these handles are held. Missing files remain visible but block deployment.
/// </summary>
internal sealed class ReviewedUploadFiles
{
    private readonly Dictionary<string, string?> _hashes;

    private ReviewedUploadFiles(Dictionary<string, string?> hashes) => _hashes = hashes;

    public int MissingCount => _hashes.Values.Count(hash => hash is null);

    public static ReviewedUploadFiles Capture(DeploymentPlan plan)
    {
        var hashes = new Dictionary<string, string?>(StringComparer.OrdinalIgnoreCase);
        foreach (var operation in plan.Operations.Where(operation => operation.Kind == DeploymentOperationKind.Upload))
        {
            if (hashes.ContainsKey(operation.LocalPath)) continue;
            if (!File.Exists(operation.LocalPath))
            {
                hashes.Add(operation.LocalPath, null);
                continue;
            }

            using var stream = File.OpenRead(operation.LocalPath);
            hashes.Add(operation.LocalPath, Convert.ToHexString(SHA256.HashData(stream)));
        }
        return new ReviewedUploadFiles(hashes);
    }

    public IDisposable AcquireValidated(CancellationToken cancellationToken)
    {
        var lease = new ReadLease();
        try
        {
            foreach (var (path, expected) in _hashes)
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (expected is null) throw new InvalidOperationException($"Upload file was missing during review: {path}. Run Dry Run again.");
                FileStream stream;
                try { stream = File.OpenRead(path); }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    throw new InvalidOperationException($"Upload file is missing or unreadable: {path}. Run Dry Run again.", ex);
                }
                lease.Add(stream);
                if (!string.Equals(Convert.ToHexString(SHA256.HashData(stream)), expected, StringComparison.Ordinal))
                    throw new InvalidOperationException($"Upload file changed after review: {path}. Run Dry Run again.");
            }
            return lease;
        }
        catch
        {
            lease.Dispose();
            throw;
        }
    }

    private sealed class ReadLease : IDisposable
    {
        private readonly List<FileStream> _streams = [];
        public void Add(FileStream stream) => _streams.Add(stream);
        public void Dispose()
        {
            foreach (var stream in _streams) stream.Dispose();
            _streams.Clear();
        }
    }
}

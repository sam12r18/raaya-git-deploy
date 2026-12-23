using System.Security.Cryptography;
using System.Text;

namespace RaayaGitDeploy.Android.Core.Direct;

public sealed record DirectGitEntry(string Path, string Mode, string Sha, long Size);

public interface IDirectGitSource
{
    Task<IReadOnlyList<DirectGitHubBranch>> GetBranchesAsync(string repository, CancellationToken ct);
    Task<bool> IsAncestorAsync(string repository, string baseSha, string headSha, CancellationToken ct);
    Task<IReadOnlyList<DirectGitEntry>> GetTreeAsync(string repository, string sha, CancellationToken ct);
    Task<byte[]> ReadBlobAsync(string repository, string sha, long size, CancellationToken ct);
}

public interface IDirectCommitSource : IDirectGitSource
{
    Task<IReadOnlyList<DirectGitHubCommit>> GetCommitsAsync(string repository, string headSha, CancellationToken ct);
    async Task<DirectCommitHistoryPage> GetCommitPageAsync(string repository,string headSha,int page,CancellationToken ct)
    {
        if(page!=1)throw new ArgumentOutOfRangeException(nameof(page));
        return new(page,await GetCommitsAsync(repository,headSha,ct).ConfigureAwait(false),false);
    }
    Task<DirectGitHubCommitFiles> GetCommitFilesAsync(string repository, string commitSha, CancellationToken ct);
}

public static class DirectGitBlob
{
    public static bool Verify(string expectedSha, byte[] bytes)
    {
        // Git object IDs are defined by SHA-1 over this exact prefix and byte sequence.
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA1);
        hash.AppendData(Encoding.ASCII.GetBytes("blob " + bytes.LongLength.ToString(System.Globalization.CultureInfo.InvariantCulture) + "\0"));
        hash.AppendData(bytes);
        return string.Equals(Convert.ToHexString(hash.GetHashAndReset()), expectedSha, StringComparison.OrdinalIgnoreCase);
    }
}

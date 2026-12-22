using System.Text.Json;
using RaayaGitDeploy.Core.Git;

namespace RaayaGitDeploy.Infrastructure.GitCli;

/// <summary>Per-user, path-only workspace preference. Does not read or save credentials.</summary>
public sealed class JsonLastRepositoryStore(string storagePath) : ILastRepositoryStore
{
    private static readonly JsonSerializerOptions SerializerOptions = new(JsonSerializerDefaults.Web);
    private readonly SemaphoreSlim _gate = new(1, 1);
    public string StoragePath { get; } = Path.GetFullPath(storagePath);

    public async Task<string?> LoadAsync(CancellationToken cancellationToken)
    {
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (!File.Exists(StoragePath)) return null;
            try
            {
                await using var stream = File.OpenRead(StoragePath);
                var value = await JsonSerializer.DeserializeAsync<WorkspacePreference>(stream, SerializerOptions, cancellationToken).ConfigureAwait(false);
                var path = value?.RepositoryPath;
                return !string.IsNullOrWhiteSpace(path) && Path.IsPathFullyQualified(path)
                    ? Path.GetFullPath(path)
                    : null;
            }
            catch (Exception exception) when (exception is JsonException or ArgumentException or NotSupportedException)
            {
                // A malformed preference must never prevent the app from opening manually.
                return null;
            }
        }
        finally { _gate.Release(); }
    }

    public async Task SaveAsync(string repositoryPath, CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(repositoryPath);
        if (!Path.IsPathFullyQualified(repositoryPath))
            throw new ArgumentException("Expected an absolute local repository path.", nameof(repositoryPath));

        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        var temporaryPath = $"{StoragePath}.{Guid.NewGuid():N}.tmp";
        try
        {
            var directory = Path.GetDirectoryName(StoragePath);
            if (!string.IsNullOrWhiteSpace(directory)) Directory.CreateDirectory(directory);
            await using (var stream = new FileStream(temporaryPath, FileMode.CreateNew, FileAccess.Write, FileShare.None, 4096, FileOptions.Asynchronous))
                await JsonSerializer.SerializeAsync(stream, new WorkspacePreference(Path.GetFullPath(repositoryPath)), SerializerOptions, cancellationToken).ConfigureAwait(false);
            cancellationToken.ThrowIfCancellationRequested();
            File.Move(temporaryPath, StoragePath, overwrite: true);
        }
        finally
        {
            try { File.Delete(temporaryPath); }
            finally { _gate.Release(); }
        }
    }

    private sealed record WorkspacePreference(string RepositoryPath);
}

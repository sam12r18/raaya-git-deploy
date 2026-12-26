using System.Text.Json;

namespace RaayaGitDeploy.Infrastructure.Settings;

// Metadata only. File buffers, host profiles, credentials and commands never enter this record.
public sealed record DesktopSession(string RepositoryPath, string Branch, string Head, string Section, string[] Files, string? ActiveFile)
{
    public bool Matches(string root, string branch, string head) =>
        string.Equals(Path.TrimEndingDirectorySeparator(RepositoryPath), Path.TrimEndingDirectorySeparator(root), StringComparison.OrdinalIgnoreCase)
        && Branch == branch && Head == head;

    internal DesktopSession Normalize()
    {
        if (!Path.IsPathFullyQualified(RepositoryPath) || string.IsNullOrWhiteSpace(Branch) || string.IsNullOrWhiteSpace(Head))
            throw new ArgumentException("Invalid workspace identity.");
        var files = (Files ?? []).Where(IsRelativeFile).Distinct(StringComparer.OrdinalIgnoreCase).Take(12).ToArray();
        return this with {
            RepositoryPath=Path.GetFullPath(RepositoryPath),
            Section=Section is "Projects" or "Commits" or "ProjectFiles" or "History" ? Section : "Commits",
            Files=files,
            ActiveFile=files.Contains(ActiveFile, StringComparer.OrdinalIgnoreCase) ? ActiveFile : null
        };
    }

    private static bool IsRelativeFile(string? path) => !string.IsNullOrWhiteSpace(path) && path.Length <= 1024
        && !path.Contains('\\') && !path.Contains(':') && !path.Any(char.IsControl)
        && path.Split('/').All(segment => segment.Length>0 && segment is not "." and not ".." && !segment.Equals(".git",StringComparison.OrdinalIgnoreCase));
}

public sealed class JsonDesktopSessionStore(string storagePath)
{
    private static readonly JsonSerializerOptions Options=new(JsonSerializerDefaults.Web);
    public string StoragePath {get;}=Path.GetFullPath(storagePath);
    public DesktopSession? Load()
    {
        try {
            if(!File.Exists(StoragePath)||new FileInfo(StoragePath).Length>32768)return null;
            return JsonSerializer.Deserialize<DesktopSession>(File.ReadAllText(StoragePath),Options)?.Normalize();
        } catch(Exception ex) when(ex is IOException or UnauthorizedAccessException or JsonException or ArgumentException or NotSupportedException) {return null;}
    }
    public void Save(DesktopSession state)
    {
        var normalized=state.Normalize();
        var temp=StoragePath+"."+Guid.NewGuid().ToString("N")+".tmp";
        try {
            Directory.CreateDirectory(Path.GetDirectoryName(StoragePath)!);
            using(var stream=new FileStream(temp,FileMode.CreateNew,FileAccess.Write,FileShare.None)) {
                JsonSerializer.Serialize(stream,normalized,Options);stream.Flush(true);
            }
            File.Move(temp,StoragePath,true);
        } finally {try {File.Delete(temp);} catch(Exception ex) when(ex is IOException or UnauthorizedAccessException) {}}
    }
}

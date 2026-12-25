using System.Text.Json;
using RaayaGitDeploy.Core.Settings;

namespace RaayaGitDeploy.Infrastructure.Settings;

/// <summary>Small, device-local, non-secret application settings. A damaged file never blocks startup.</summary>
public sealed class JsonDesktopWorkspacePreferencesStore(string storagePath)
{
    private static readonly JsonSerializerOptions SerializerOptions = new(JsonSerializerDefaults.Web);
    public string StoragePath { get; } = Path.GetFullPath(storagePath);

    public DesktopWorkspacePreferences Load()
    {
        try
        {
            if (!File.Exists(StoragePath) || new FileInfo(StoragePath).Length > 16_384)
                return DesktopWorkspacePreferences.Defaults;
            var preferences = JsonSerializer.Deserialize<DesktopWorkspacePreferences>(File.ReadAllText(StoragePath), SerializerOptions);
            return preferences is not null && Enum.IsDefined(preferences.Appearance)
                ? preferences
                : DesktopWorkspacePreferences.Defaults;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or JsonException or NotSupportedException)
        {
            return DesktopWorkspacePreferences.Defaults;
        }
    }

    public void Save(DesktopWorkspacePreferences preferences)
    {
        ArgumentNullException.ThrowIfNull(preferences);
        if (!Enum.IsDefined(preferences.Appearance))
            throw new ArgumentOutOfRangeException(nameof(preferences));
        var temporaryPath = $"{StoragePath}.{Guid.NewGuid():N}.tmp";
        try
        {
            var directory = Path.GetDirectoryName(StoragePath);
            if (!string.IsNullOrWhiteSpace(directory)) Directory.CreateDirectory(directory);
            using (var stream = new FileStream(temporaryPath, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                JsonSerializer.Serialize(stream, preferences, SerializerOptions);
                stream.Flush(flushToDisk: true);
            }
            File.Move(temporaryPath, StoragePath, overwrite: true);
        }
        finally
        {
            try { File.Delete(temporaryPath); }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException) { }
        }
    }
}

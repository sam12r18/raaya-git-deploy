using System.Text.Json;
using RaayaGitDeploy.Core.Settings;
using RaayaGitDeploy.Infrastructure.Settings;

namespace RaayaGitDeploy.Infrastructure.Tests.Settings;

public sealed class JsonDesktopWorkspacePreferencesStoreTests
{
    [Fact]
    public void DefaultsAndSavedPreferencesSurviveAStoreReopenWithoutProjectData()
    {
        var folder = Directory.CreateTempSubdirectory("raaya-ui-settings-");
        try
        {
            var file = Path.Combine(folder.FullName, "settings", "application.json");
            var first = new JsonDesktopWorkspacePreferencesStore(file);
            Assert.Equal(DesktopWorkspacePreferences.Defaults, first.Load());
            var saved = new DesktopWorkspacePreferences(DesktopWorkspaceAppearance.Dark, true);
            first.Save(saved);
            Assert.Equal(saved, new JsonDesktopWorkspacePreferencesStore(file).Load());
            using var json = JsonDocument.Parse(File.ReadAllText(file));
            Assert.Equal(new[] { "appearance", "expandNavigationOnWideWindows" }, json.RootElement.EnumerateObject().Select(property => property.Name).OrderBy(name => name).ToArray());
            Assert.Equal((int)DesktopWorkspaceAppearance.Dark, json.RootElement.GetProperty("appearance").GetInt32());
            Assert.True(json.RootElement.GetProperty("expandNavigationOnWideWindows").GetBoolean());
            first.Save(DesktopWorkspacePreferences.Defaults);
            Assert.Equal(DesktopWorkspacePreferences.Defaults, new JsonDesktopWorkspacePreferencesStore(file).Load());
            Assert.Single(Directory.EnumerateFiles(Path.GetDirectoryName(file)!));
        }
        finally { folder.Delete(recursive: true); }
    }

    [Fact]
    public void CorruptOrUnknownThemeSettingsFallBackAndDoNotPoisonTheNextSave()
    {
        var folder = Directory.CreateTempSubdirectory("raaya-ui-settings-");
        try
        {
            var file = Path.Combine(folder.FullName, "application.json");
            var store = new JsonDesktopWorkspacePreferencesStore(file);
            File.WriteAllText(file, "{broken");
            Assert.Equal(DesktopWorkspacePreferences.Defaults, store.Load());
            File.WriteAllText(file, """{"appearance":999,"expandNavigationOnWideWindows":true}""");
            Assert.Equal(DesktopWorkspacePreferences.Defaults, store.Load());
            var valid = new DesktopWorkspacePreferences(DesktopWorkspaceAppearance.System, true);
            store.Save(valid);
            Assert.Throws<ArgumentOutOfRangeException>(() => store.Save(new((DesktopWorkspaceAppearance)999, false)));
            Assert.Equal(valid, store.Load());
        }
        finally { folder.Delete(recursive: true); }
    }
}

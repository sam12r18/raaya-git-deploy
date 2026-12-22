using System.Text.Json;
using RaayaGitDeploy.Infrastructure.GitCli;

namespace RaayaGitDeploy.Infrastructure.Tests.GitCli;

public sealed class JsonLastRepositoryStoreTests
{
    [Fact]
    public async Task FreshInstanceLoadsOnlyTheLastAbsoluteRepositoryPath()
    {
        var folder = Directory.CreateTempSubdirectory("raaya-preference-");
        try
        {
            var preference = Path.Combine(folder.FullName, "settings", "workspace.json");
            var first = folder.CreateSubdirectory("first").FullName;
            var second = folder.CreateSubdirectory("second").FullName;
            var store = new JsonLastRepositoryStore(preference);
            Assert.Null(await store.LoadAsync(TestContext.Current.CancellationToken));
            await store.SaveAsync(first, TestContext.Current.CancellationToken);
            await store.SaveAsync(second, TestContext.Current.CancellationToken);
            Assert.Equal(second, await new JsonLastRepositoryStore(preference).LoadAsync(TestContext.Current.CancellationToken));
            using var json = JsonDocument.Parse(await File.ReadAllTextAsync(preference, TestContext.Current.CancellationToken));
            var property = Assert.Single(json.RootElement.EnumerateObject());
            Assert.Equal("repositoryPath", property.Name);
            Assert.Equal(second, property.Value.GetString());
            Assert.Single(Directory.EnumerateFiles(Path.GetDirectoryName(preference)!));
        }
        finally { folder.Delete(recursive: true); }
    }

    [Fact]
    public async Task MalformedAndRelativePreferencesAreTreatedAsMissingAndManualSaveRecovers()
    {
        var folder = Directory.CreateTempSubdirectory("raaya-preference-");
        try
        {
            var preference = Path.Combine(folder.FullName, "workspace.json");
            var store = new JsonLastRepositoryStore(preference);
            await File.WriteAllTextAsync(preference, "{broken", TestContext.Current.CancellationToken);
            Assert.Null(await store.LoadAsync(TestContext.Current.CancellationToken));
            await File.WriteAllTextAsync(preference, """{"repositoryPath":"relative/repo"}""", TestContext.Current.CancellationToken);
            Assert.Null(await store.LoadAsync(TestContext.Current.CancellationToken));
            await Assert.ThrowsAsync<ArgumentException>(() => store.SaveAsync("relative/repo", TestContext.Current.CancellationToken));
            await store.SaveAsync(folder.FullName, TestContext.Current.CancellationToken);
            Assert.Equal(folder.FullName, await store.LoadAsync(TestContext.Current.CancellationToken));
        }
        finally { folder.Delete(recursive: true); }
    }
}

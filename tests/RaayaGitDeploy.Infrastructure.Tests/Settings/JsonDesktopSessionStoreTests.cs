using RaayaGitDeploy.Infrastructure.Settings;

namespace RaayaGitDeploy.Infrastructure.Tests.Settings;

public sealed class JsonDesktopSessionStoreTests
{
    [Fact]
    public void MetadataOnlyRoundTripAndInvalidPathsAreFiltered()
    {
        var folder=Directory.CreateTempSubdirectory();
        try
        {
            var store=new JsonDesktopSessionStore(Path.Combine(folder.FullName,"session.json"));
            Assert.Null(store.Load());
            var state=new DesktopSession(folder.FullName,"main","abc","ProjectFiles",["src/a.cs","../bad","src/a.cs","C:/bad"],"src/a.cs");
            store.Save(state);
            var restored=Assert.IsType<DesktopSession>(store.Load());
            Assert.Equal(["src/a.cs"],restored.Files);
            Assert.Equal("src/a.cs",restored.ActiveFile);
            Assert.Equal("ProjectFiles",restored.Section);
            Assert.False(restored.Matches(folder.FullName,"other","abc"));
            Assert.False(restored.Matches(folder.FullName,"main","def"));
            Assert.True(restored.Matches(folder.FullName,"main","abc"));
            File.WriteAllText(store.StoragePath,"{broken");
            Assert.Null(store.Load());
            store.Save(state with { Section="Terminal", ActiveFile="../bad" });
            Assert.Equal("Commits",store.Load()!.Section);
            Assert.Null(store.Load()!.ActiveFile);
        }
        finally {folder.Delete(true);}
    }
}

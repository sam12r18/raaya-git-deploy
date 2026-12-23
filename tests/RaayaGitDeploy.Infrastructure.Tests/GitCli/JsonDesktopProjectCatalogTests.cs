using RaayaGitDeploy.Core.Deployment;
using RaayaGitDeploy.Infrastructure.GitCli;

namespace RaayaGitDeploy.Infrastructure.Tests.GitCli;

public sealed class JsonDesktopProjectCatalogTests
{
    [Fact]
    public async Task ProjectsRememberOnlyTheirOwnVerifiedTargetAndPreviewPreference()
    {
        var ct=TestContext.Current.CancellationToken;
        var folder=Path.Combine(Path.GetTempPath(),Guid.NewGuid().ToString("N"));
        var file=Path.Combine(folder,"projects.json");
        var first=Path.Combine(folder,"repo-a");var second=Path.Combine(folder,"repo-b");
        var target=ServerProfilePolicy.Create("prod","Prod","ftp.example.test",21,"user","/","private-reference",ServerTransportKind.Ftps,[new("public","/public_html")]);
        try{
            var store=new JsonDesktopProjectCatalog(file);
            await store.RememberAsync(first,ct);await store.RememberAsync(second,ct);
            await store.BindAsync(first,target,false,ct);
            await store.RecordBranchAsync(first,"main",2,3,ct);
            await store.RememberAsync(first,ct);
            var records=await new JsonDesktopProjectCatalog(file).LoadAsync(ct);
            Assert.Equal(2,records.Count);
            var saved=records.Single(p=>p.RepositoryPath==first);
            Assert.Equal("prod",saved.TargetId);
            Assert.False(saved.PreviewBeforeUpload);
            Assert.Equal("main • 3 incoming / 2 ahead",saved.GitSummary);
            Assert.Same(target,saved.ResolveTarget([target]));
            Assert.Null(saved.ResolveTarget([target with{Host="changed.example.test"}]));
            Assert.Null(records.Single(p=>p.RepositoryPath==second).ResolveTarget([target]));
            Assert.DoesNotContain("private-reference",await File.ReadAllTextAsync(file,ct));
        } finally {if(Directory.Exists(folder))Directory.Delete(folder,true);}
    }

    [Fact]
    public async Task BindingCannotCreateAnUnopenedProject()
    {
        var ct=TestContext.Current.CancellationToken;
        var folder=Path.Combine(Path.GetTempPath(),Guid.NewGuid().ToString("N"));
        var target=ServerProfilePolicy.Create("prod","Prod","ftp.example.test",21,"user","/","ref",ServerTransportKind.Ftps);
        await Assert.ThrowsAsync<InvalidOperationException>(()=>new JsonDesktopProjectCatalog(Path.Combine(folder,"projects.json")).BindAsync(Path.Combine(folder,"repo"),target,false,ct));
        Assert.False(Directory.Exists(folder));
    }
}

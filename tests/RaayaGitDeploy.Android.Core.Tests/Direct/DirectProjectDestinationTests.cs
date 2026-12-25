using RaayaGitDeploy.Android.Core.Direct;
using RaayaGitDeploy.Core.Deployment;

namespace RaayaGitDeploy.Android.Core.Tests.Direct;

public sealed class DirectProjectDestinationTests
{
    private static ServerProfile Host()=>ServerProfilePolicy.Create("shared","Host","example.test",21,"user","/legacy","ref-only",ServerTransportKind.Ftps,[new(".","/legacy")]);
    private static DirectProject Project(string name)=>DirectProject.Create(name,"owner/"+name,"main","shared","owner").WithFetched(new string('a',40)).WithPulled();

    [Fact]
    public async Task TwoProjectsShareCredentialsButPersistIndependentEffectiveDestinations()
    {
        var ct=TestContext.Current.CancellationToken;
        var folder=Path.Combine(Path.GetTempPath(),Guid.NewGuid().ToString("N"));var file=Path.Combine(folder,"projects.json");
        var host=Host();var profiles=new MemoryProfiles(host);
        try{
            var store=new DirectProjectWorkspace(file);
            var first=Project("first").WithDestination(host,"/first",[new("public","/first/site")]);
            var second=Project("second").WithDestination(host,"/second",[new(".","/second")]);
            await store.SaveAsync(first,ct);await store.SaveAsync(second,ct);
            var reopened=new DirectProjectWorkspace(file);
            var a=Assert.Single(await new DirectProjectTargetStore(reopened,profiles,first).LoadAsync(ct));
            var b=Assert.Single(await new DirectProjectTargetStore(reopened,profiles,second).LoadAsync(ct));
            Assert.Equal(host.KeyReference,a.KeyReference);Assert.Equal(host.KeyReference,b.KeyReference);
            Assert.Equal("/first/site/index.php",DeploymentPathMappings.Resolve(a.PathMappings!,"public/index.php"));
            Assert.Equal("/second/public/index.php",DeploymentPathMappings.Resolve(b.PathMappings!,"public/index.php"));
            Assert.True(a.UsesProjectDestination);Assert.True(b.UsesProjectDestination);
            Assert.NotEqual(ServerTargetIdentity.Fingerprint(a),ServerTargetIdentity.Fingerprint(b));
            Assert.Equal("/legacy",profiles.Current.RemoteRoot);
            Assert.DoesNotContain("ref-only",await File.ReadAllTextAsync(file,ct));
            var changed=first.WithDestination(host,"/changed",[new(".","/changed")]);await reopened.SaveAsync(changed,ct);
            await Assert.ThrowsAsync<InvalidOperationException>(()=>new DirectProjectTargetStore(reopened,profiles,first).LoadAsync(ct));
            Assert.Equal("/second",Assert.Single(await new DirectProjectTargetStore(reopened,profiles,second).LoadAsync(ct)).RemoteRoot);
            var scoped=new DirectProjectTargetStore(reopened,profiles,changed);
            Assert.Throws<InvalidOperationException>(()=>scoped.RequireScope(second.Repository,second.Branch,second.PulledHead!,changed.Id));
            profiles.Current=host with{Host="other.example.test"};
            Assert.Empty(await scoped.LoadAsync(ct));
            Assert.Empty(await new DirectProjectTargetStore(reopened,profiles,second).LoadAsync(ct));
        }finally{if(Directory.Exists(folder))Directory.Delete(folder,true);}
    }

    [Fact]
    public void MigrationRequiresMatchingEvidenceOrUniqueBindingWithoutContradiction()
    {
        var host=Host();var first=Project("first");var second=Project("second");var fingerprint=ServerTargetIdentity.Fingerprint(host);
        var sha=new string('a',40);
        var matched=first.WithPublication(sha,new(DirectPublicationState.Published,1,0,0,0,fingerprint,DateTimeOffset.UtcNow));
        var mismatched=first.WithPublication(sha,new(DirectPublicationState.Published,1,0,0,0,new string('B',64),DateTimeOffset.UtcNow));
        Assert.Null(DirectProjectDestination.Legacy(first,host,[first,second],[]));
        Assert.NotNull(DirectProjectDestination.Legacy(first,host,[first],[]));
        Assert.Null(DirectProjectDestination.Legacy(mismatched,host,[mismatched],[]));
        Assert.Null(DirectProjectDestination.Legacy(mismatched,host,[mismatched,second],[]));
        var migrated=DirectProjectDestination.Legacy(matched,host,[matched,second],[]);
        Assert.NotNull(migrated);Assert.Equal(fingerprint,migrated!.TargetFingerprint);Assert.Equal("/legacy",migrated.RemoteRoot);
        var noLongerMatching=host with{RemoteRoot="/changed",PathMappings=[new(".","/changed")]};
        Assert.Null(DirectProjectDestination.Legacy(matched,noLongerMatching,[matched,second],[]));
        var run=new DeploymentHistoryEntry("run",DateTimeOffset.UtcNow,host.Id,host.DisplayName,true,[],
            RepositoryPath:"github:"+first.Repository,ServerTargetFingerprint:fingerprint,ProjectId:first.Id);
        Assert.NotNull(DirectProjectDestination.Legacy(first,host,[first,second],[run]));
        Assert.Null(DirectProjectDestination.Legacy(second,host,[first,second],[run]));
        Assert.Null(DirectProjectDestination.Legacy(first,host,[first],[run with{ServerTargetFingerprint="different"}]));
    }

    [Fact]
    public void ExplicitDestinationRejectsEscapingMappingsAndReusesNoCredentialMaterial()
    {
        var host=Host();var project=Project("project");
        Assert.Throws<ArgumentException>(()=>project.WithDestination(host,"/target",[new(".","/other")]));
        Assert.Throws<ArgumentException>(()=>project.WithDestination(host,"/target",[new("../","/target")]));
        var bound=project.WithDestination(host,"/target",[new(".","/target")]);
        Assert.Null(bound.ResolveTarget([host with{Username="someone-else"}]));
        Assert.Equal("rotated-ref",bound.ResolveTarget([host with{KeyReference="rotated-ref"}])!.KeyReference);
    }
    private sealed class MemoryProfiles(ServerProfile host):IServerProfileStore
    {
        public ServerProfile Current{get;set;}=host;
        public Task<IReadOnlyList<ServerProfile>> LoadAsync(CancellationToken ct)=>Task.FromResult<IReadOnlyList<ServerProfile>>([Current]);
        public Task UpsertAsync(ServerProfile profile,CancellationToken ct)=>throw new NotSupportedException();
        public Task DeleteAsync(string id,CancellationToken ct)=>throw new NotSupportedException();
    }
}

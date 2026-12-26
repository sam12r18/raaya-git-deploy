using RaayaGitDeploy.Core.Deployment;
using RaayaGitDeploy.Infrastructure.GitCli;

namespace RaayaGitDeploy.Infrastructure.Tests.GitCli;

public sealed class JsonDesktopProjectCatalogTests
{
    [Fact]
    public async Task ManualDeclarationsAreSeparateAndPersistOnlyForExactProjectCommitAndDestination()
    {
        var ct=TestContext.Current.CancellationToken;
        var folder=Path.Combine(Path.GetTempPath(),Guid.NewGuid().ToString("N"));
        var file=Path.Combine(folder,"projects.json");
        var first=Path.Combine(folder,"a");var second=Path.Combine(folder,"b");
        var sha=new string('a',40);var otherSha=new string('b',40);
        var raw=ServerProfilePolicy.Create("connection","Test","example.invalid",21,"user","/","ref",ServerTransportKind.Ftp);
        var target=DesktopProjectEntry.WithProjectDestination(raw,"/a",[new(".","/a")]);
        var other=DesktopProjectEntry.WithProjectDestination(raw,"/b",[new(".","/b")]);
        try
        {
            var store=new JsonDesktopProjectCatalog(file);
            await store.RememberAsync(first,ct);await store.RememberAsync(second,ct);
            await store.BindAsync(first,target,false,ct);await store.BindAsync(second,target,false,ct);
            var verified=new CommitPublicationResult(CommitPublicationState.Published,1,0,0,0,ServerTargetIdentity.Fingerprint(target),DateTimeOffset.UtcNow,ComparedHead:sha);
            await store.RecordPublicationAsync(first,sha,verified,ct);
            await store.SetManualPublicationsAsync(first,target,[sha,sha],true,ct);
            await store.RecordBranchAsync(first,"main",2,3,ct);
            var reopened=new JsonDesktopProjectCatalog(file);
            var entries=await reopened.LoadAsync(ct);
            var a=entries.Single(p=>p.RepositoryPath==first);var b=entries.Single(p=>p.RepositoryPath==second);
            Assert.NotNull(a.ManualPublicationFor(sha,target));
            Assert.Equal(verified,a.PublicationFor(sha,target));
            Assert.Null(a.ManualPublicationFor(otherSha,target));
            Assert.Null(a.ManualPublicationFor(sha,other));
            var samePathDifferentId=target with{Id="different-id"};
            Assert.Null(a.ManualPublicationFor(sha,samePathDifferentId));
            Assert.Null(a.PublicationFor(sha,samePathDifferentId));
            Assert.Null(b.ManualPublicationFor(sha,target));
            await reopened.BindAsync(first,samePathDifferentId,false,ct);
            a=(await reopened.LoadAsync(ct)).Single(p=>p.RepositoryPath==first);
            Assert.Null(a.ManualPublicationFor(sha,samePathDifferentId));
            Assert.Null(a.PublicationFor(sha,samePathDifferentId));
            await reopened.BindAsync(first,target,false,ct);
            a=(await reopened.LoadAsync(ct)).Single(p=>p.RepositoryPath==first);
            Assert.NotNull(a.ManualPublicationFor(sha,target));
            Assert.Equal(verified,a.PublicationFor(sha,target));
            await Assert.ThrowsAsync<InvalidOperationException>(()=>reopened.SetManualPublicationsAsync(first,other,[sha],true,ct));
            await reopened.SetManualPublicationsAsync(first,target,[sha],false,ct);
            a=(await reopened.LoadAsync(ct)).Single(p=>p.RepositoryPath==first);
            Assert.Null(a.ManualPublicationFor(sha,target));
            Assert.Equal(verified,a.PublicationFor(sha,target));
        }
        finally{if(Directory.Exists(folder))Directory.Delete(folder,true);}
    }

    [Theory]
    [InlineData(ServerTransportKind.Ftp, ServerAuthenticationMode.ExternalCredentialReference)]
    [InlineData(ServerTransportKind.Ftps, ServerAuthenticationMode.ExternalCredentialReference)]
    [InlineData(ServerTransportKind.Sftp, ServerAuthenticationMode.SshKey)]
    [InlineData(ServerTransportKind.Sftp, ServerAuthenticationMode.SshPassword)]
    public async Task ProjectDestinationPreservesSavedAuthenticationAndTrustAcrossSaveAndReload(
        ServerTransportKind transport, ServerAuthenticationMode authentication)
    {
        var ct=TestContext.Current.CancellationToken;
        var folder=Path.Combine(Path.GetTempPath(),Guid.NewGuid().ToString("N"));
        var file=Path.Combine(folder,"projects.json");
        var first=Path.Combine(folder,"first");
        var second=Path.Combine(folder,"second");
        var password=authentication==ServerAuthenticationMode.SshPassword;
        var reference=password?"ssh-password:00000000000000000000000000000001":"synthetic-private-reference";
        var sshPin=password?Convert.ToBase64String(new byte[32]).TrimEnd('='):null;
        var tlsPin=transport==ServerTransportKind.Ftps?new string('A',64):null;
        var connection=ServerProfilePolicy.Create("shared","Shared","server.example.test",null,"test-user","/default",
            reference,transport,ftpsCertificateSha256:tlsPin,ftpsCertificateAutoPinned:tlsPin is not null,
            authentication:authentication,sshHostKeySha256:sshPin);
        try
        {
            var catalog=new JsonDesktopProjectCatalog(file);
            await catalog.RememberAsync(first,ct);
            await catalog.RememberAsync(second,ct);
            var original=(await catalog.LoadAsync(ct)).Single(x=>x.RepositoryPath==first);
            // The same helper drives the settings preview, Save and subsequent ResolveTarget.
            var target=DesktopProjectEntry.WithProjectDestination(connection,"/project-a",[new(".","/project-a")]);
            Assert.Equal(authentication,target.AuthenticationMode);
            Assert.Equal(reference,target.KeyReference);
            Assert.Equal(sshPin,target.SshHostKeySha256);
            Assert.Equal(tlsPin,target.FtpsCertificateSha256);
            Assert.Equal(connection.FtpsCertificateAutoPinned,target.FtpsCertificateAutoPinned);
            Assert.True(target.UsesProjectDestination);
            Assert.False(connection.UsesProjectDestination);
            await catalog.SaveProjectSettingsAsync(first,target,true,[],null,ct);
            var reloaded=await new JsonDesktopProjectCatalog(file).LoadAsync(ct);
            var saved=reloaded.Single(x=>x.RepositoryPath==first);
            Assert.True(saved.MatchesProjectSettings(original,target,true,[],null,[]));
            var effective=Assert.IsType<ServerProfile>(saved.ResolveTarget([connection]));
            Assert.Equal(authentication,effective.AuthenticationMode);
            Assert.Equal(reference,effective.KeyReference);
            Assert.Equal(sshPin,effective.SshHostKeySha256);
            Assert.Equal(tlsPin,effective.FtpsCertificateSha256);
            Assert.Equal("/project-a",effective.RemoteRoot);
            Assert.Equal(ServerTargetIdentity.Fingerprint(target),ServerTargetIdentity.Fingerprint(effective));
            Assert.Null(reloaded.Single(x=>x.RepositoryPath==second).ResolveTarget([connection]));
            var content=await File.ReadAllTextAsync(file,ct);
            Assert.DoesNotContain(reference,content);
            if(sshPin is not null)
            {
                Assert.DoesNotContain(sshPin,content);
                Assert.Throws<ArgumentException>(()=>DesktopProjectEntry.WithProjectDestination(
                    connection with {SshHostKeySha256=null},"/project-a",null));
            }
        }
        finally {if(Directory.Exists(folder))Directory.Delete(folder,true);}
    }

    [Fact]
    public async Task Shared_connection_keeps_project_folders_and_legacy_fingerprint_isolated()
    {
        var ct=TestContext.Current.CancellationToken;
        var folder=Path.Combine(Path.GetTempPath(),Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(folder);
        try
        {
            var file=Path.Combine(folder,"projects.json");
            var connection=ServerProfilePolicy.Create("shared","Shared","ftp.example.test",21,"account","/legacy","credential:shared",ServerTransportKind.Ftps);
            var first=Path.Combine(folder,"a");var second=Path.Combine(folder,"b");
            var legacy=new DesktopProjectEntry(first,connection.Id,ServerTargetIdentity.Fingerprint(connection));
            await File.WriteAllTextAsync(file,System.Text.Json.JsonSerializer.Serialize(new[]{legacy,new DesktopProjectEntry(second)},new System.Text.Json.JsonSerializerOptions(System.Text.Json.JsonSerializerDefaults.Web)),ct);
            var catalog=new JsonDesktopProjectCatalog(file);
            await catalog.CaptureLegacyDestinationAsync(first,[connection],ct);
            var migrated=(await catalog.LoadAsync(ct)).Single(x=>x.RepositoryPath==first);
            Assert.Equal("/legacy",migrated.ProjectRemoteRoot);
            Assert.Equal(legacy.TargetFingerprint,migrated.TargetFingerprint);
            var a=DesktopProjectEntry.WithProjectDestination(connection,"/a",[new("public","/a/site")]);
            var b=DesktopProjectEntry.WithProjectDestination(connection,"/b",[new("public","/b/site")]);
            await catalog.SaveProjectSettingsAsync(first,a,false,[],null,ct);
            await catalog.SaveProjectSettingsAsync(second,b,false,[],null,ct);
            var reloaded=await new JsonDesktopProjectCatalog(file).LoadAsync(ct);
            var changedRaw=connection with {RemoteRoot="/raw-changed"};
            var effectiveA=reloaded.Single(x=>x.RepositoryPath==first).ResolveTarget([changedRaw])!;
            var effectiveB=reloaded.Single(x=>x.RepositoryPath==second).ResolveTarget([changedRaw])!;
            Assert.True(effectiveA.UsesProjectDestination);
            Assert.Equal(effectiveA.Id,effectiveB.Id);
            Assert.Equal(connection.KeyReference,effectiveA.KeyReference);
            Assert.Equal("/a/site/index.php",DeploymentPathMappings.Resolve(effectiveA.PathMappings!,"public/index.php"));
            Assert.Equal("/b/site/index.php",DeploymentPathMappings.Resolve(effectiveB.PathMappings!,"public/index.php"));
            Assert.NotEqual(ServerTargetIdentity.Fingerprint(effectiveA),ServerTargetIdentity.Fingerprint(effectiveB));
            Assert.Null(reloaded[0].ResolveTarget([changedRaw with {Host="other.example.test"}]));
            Assert.Null(legacy.ResolveTarget([changedRaw]));
            Assert.DoesNotContain("credential:shared",await File.ReadAllTextAsync(file,ct));
        }
        finally {Directory.Delete(folder,true);}
    }

    [Fact]
    public async Task IconSettingsPersistPerProjectWithoutRequiringHostAndPreserveTarget()
    {
        var directory = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        try
        {
            var catalog = new JsonDesktopProjectCatalog(Path.Combine(directory, "projects.json"));
            var a = Path.Combine(directory, "a"); var b = Path.Combine(directory, "b");
            var token = CancellationToken.None;
            var target = new ServerProfile("target", "Target", "example.test", 22, "user", "/", ServerAuthenticationMode.SshKey, "key");
            await catalog.RememberAsync(a, token); await catalog.RememberAsync(b, token);
            await catalog.BindAsync(a, target, false, token);
            var icon = new string('a',64) + ".png";
            await catalog.SaveProjectSettingsAsync(a, null, true, ["docs"], icon, token);
            var loaded = await new JsonDesktopProjectCatalog(Path.Combine(directory,"projects.json")).LoadAsync(token);
            Assert.Equal(icon,loaded.Single(x=>x.RepositoryPath==a).IconFile);
            Assert.Equal(target.Id,loaded.Single(x=>x.RepositoryPath==a).TargetId);
            Assert.Null(loaded.Single(x=>x.RepositoryPath==b).IconFile);
            await catalog.SaveProjectSettingsAsync(b,null,false,[],icon,token);
            await catalog.SaveProjectSettingsAsync(a,null,false,[],null,token);
            Assert.Null((await catalog.LoadAsync(token)).Single(x=>x.RepositoryPath==a).IconFile);
            Assert.Throws<ArgumentException>(()=>{ _ = catalog.SaveProjectSettingsAsync(a,null,false,[],"../unsafe.png",token); });
        }
        finally { Directory.Delete(directory,true); }
    }

    [Fact]
    public async Task SettingsSaveReadbackVerifiesIconDestinationAndRulesTogether()
    {
        var ct=TestContext.Current.CancellationToken;
        var folder=Path.Combine(Path.GetTempPath(),Guid.NewGuid().ToString("N"));
        var file=Path.Combine(folder,"projects.json");
        var root=Path.Combine(folder,"repo");var other=Path.Combine(folder,"other");
        var profile=ServerProfilePolicy.Create("target","Target","ftp.example.test",21,"user","/","private-reference",ServerTransportKind.Ftps);
        var icon=new string('a',64)+".png";
        var rule=ProjectTestRule.Normalize(new ProjectTestRule("rule","Node tests",ProjectTestRunner.Node,".","tests",[".test.js"],null));
        try{
            var store=new JsonDesktopProjectCatalog(file);
            await store.RememberAsync(root,ct);await store.RememberAsync(other,ct);
            var original=(await store.LoadAsync(ct)).Single(x=>x.RepositoryPath==root);
            await store.SaveProjectSettingsAsync(root,profile,true,["docs","tests"],icon,ct,[rule]);
            var loaded=await new JsonDesktopProjectCatalog(file).LoadAsync(ct);
            var saved=loaded.Single(x=>x.RepositoryPath==root);
            Assert.True(saved.MatchesProjectSettings(original,profile,true,["docs","tests"],icon,[rule]));
            Assert.False(saved.MatchesProjectSettings(original,profile with{RemoteRoot="/changed"},true,["docs","tests"],icon,[rule]));
            Assert.False(saved.MatchesProjectSettings(original,profile,false,["docs","tests"],icon,[rule]));
            Assert.False(saved.MatchesProjectSettings(original,profile,true,["docs"],icon,[rule]));
            Assert.False(saved.MatchesProjectSettings(original,profile,true,["docs","tests"],null,[rule]));
            Assert.False(saved.MatchesProjectSettings(original,profile,true,["docs","tests"],icon,[]));
            Assert.Null(loaded.Single(x=>x.RepositoryPath==other).TargetId);
            Assert.DoesNotContain("private-reference",await File.ReadAllTextAsync(file,ct));
            await store.SaveProjectSettingsAsync(root,null,false,[],null,ct,[]);
            var noTargetChange=(await store.LoadAsync(ct)).Single(x=>x.RepositoryPath==root);
            Assert.True(noTargetChange.MatchesProjectSettings(saved,null,false,[],null,[]));
        } finally {if(Directory.Exists(folder))Directory.Delete(folder,true);}
    }

    [Fact]
    public async Task ImportedIconIsManagedLocallyAndInvalidReferencesAreRejected()
    {
        var directory=Path.Combine(Path.GetTempPath(),Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        try
        {
            var source=Path.Combine(directory,"source.png");
            // Valid tiny PNG (signature is additionally checked by the picker decoder before import).
            var bytes=Convert.FromBase64String("iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAQAAAC1HAwCAAAAC0lEQVR42mP8/x8AAwMCAO+a0u0AAAAASUVORK5CYII=");
            File.WriteAllBytes(source,bytes);
            var store=new DesktopProjectIconStore(Path.Combine(directory,"icons"));
            var name=await store.ImportAsync(source,CancellationToken.None);
            File.Delete(source);
            Assert.Equal(bytes,File.ReadAllBytes(store.Resolve(name)!));
            Assert.Null(store.Resolve("../source.png"));
            File.WriteAllText(source,"not an image");
            await Assert.ThrowsAsync<InvalidDataException>(()=>store.ImportAsync(source,CancellationToken.None));
        }
        finally {Directory.Delete(directory,true);}
    }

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
            Assert.Equal(ServerTargetIdentity.Fingerprint(target),ServerTargetIdentity.Fingerprint(saved.ResolveTarget([target])!));
            Assert.Null(saved.ResolveTarget([target with{Host="changed.example.test"}]));
            Assert.Null(records.Single(p=>p.RepositoryPath==second).ResolveTarget([target]));
            Assert.DoesNotContain("private-reference",await File.ReadAllTextAsync(file,ct));
        } finally {if(Directory.Exists(folder))Directory.Delete(folder,true);}
    }

    [Fact]
    public async Task PublicationEvidenceIsPersistedAndScopedToExactDestination()
    {
        var ct=TestContext.Current.CancellationToken;
        var folder=Path.Combine(Path.GetTempPath(),Guid.NewGuid().ToString("N"));
        var file=Path.Combine(folder,"projects.json");
        var root=Path.Combine(folder,"repo");
        var target=ServerProfilePolicy.Create("prod","Prod","ftp.example.test",21,"user","/","private-reference",ServerTransportKind.Ftps);
        var other=target with {RemoteRoot="/other"};
        var sha=new string('a',40);
        var result=new CommitPublicationResult(CommitPublicationState.Published,1,0,2,0,ServerTargetIdentity.Fingerprint(target),DateTimeOffset.UtcNow);
        try{
            var store=new JsonDesktopProjectCatalog(file);
            await store.RememberAsync(root,ct);
            await store.BindAsync(root,target,false,ct);
            await store.RecordPublicationAsync(root,sha,result,ct);
            var saved=(await new JsonDesktopProjectCatalog(file).LoadAsync(ct)).Single();
            Assert.Equal(result,saved.PublicationFor(sha,target));
            Assert.Null(saved.PublicationFor(sha,other));
            Assert.Null(saved.PublicationFor(new string('b',40),target));
            await store.BindAsync(root,other,false,ct);
            await Assert.ThrowsAsync<InvalidOperationException>(()=>store.RecordPublicationAsync(root,sha,result,ct));
            await store.InvalidatePublicationsAsync(root,result.TargetFingerprint,ct);
            Assert.Null((await store.LoadAsync(ct)).Single().PublicationFor(sha,target));
            Assert.DoesNotContain("private-reference",await File.ReadAllTextAsync(file,ct));
        } finally {if(Directory.Exists(folder))Directory.Delete(folder,true);}
    }

    [Fact]
    public async Task PublicationHistorySurvivesReopenAndOnlyAffectedChecksBecomeStale()
    {
        var ct=TestContext.Current.CancellationToken;
        var folder=Path.Combine(Path.GetTempPath(),Guid.NewGuid().ToString("N"));
        var file=Path.Combine(folder,"projects.json");
        var root=Path.Combine(folder,"repo");
        var target=ServerProfilePolicy.Create("prod","Prod","ftp.example.test",21,"user","/","private-reference",ServerTransportKind.Ftps);
        var fingerprint=ServerTargetIdentity.Fingerprint(target);
        var now=DateTimeOffset.UtcNow;
        try{
            var store=new JsonDesktopProjectCatalog(file);
            await store.RememberAsync(root,ct);
            await store.BindAsync(root,target,false,ct);
            var results=Enumerable.Range(1,151).Select(i=>new DesktopCommitPublication(i.ToString("x40"),
                new CommitPublicationResult(CommitPublicationState.Published,1,0,0,0,fingerprint,now,ComparedHead:new string('a',40),
                    ComparedDestinations:[i==1?"/app/changed.php":"/app/unchanged.php"]))).ToArray();
            await store.RecordPublicationsAsync(root,results,ct);
            var reopened=new JsonDesktopProjectCatalog(file);
            var before=Assert.Single(await reopened.LoadAsync(ct));
            Assert.Equal(151,before.Publications!.Count);
            Assert.All(results,r=>Assert.Equal(CommitPublicationState.Published,before.PublicationFor(r.CommitSha,target)?.State));
            await reopened.MarkPublicationsStaleAsync(root,fingerprint,["/app/changed.php"],ct);
            var after=Assert.Single(await new JsonDesktopProjectCatalog(file).LoadAsync(ct));
            Assert.NotNull(after.PublicationFor(results[0].CommitSha,target)?.InvalidatedAt);
            Assert.Null(after.PublicationFor(results[1].CommitSha,target)?.InvalidatedAt);
            Assert.Equal(now,after.PublicationFor(results[0].CommitSha,target)?.CheckedAt);
            Assert.Null(after.PublicationFor(results[0].CommitSha,target with{RemoteRoot="/other"}));
            await reopened.RecordPublicationAsync(root,results[0].CommitSha,results[0].Result with {State=CommitPublicationState.Unknown,CheckedAt=now.AddMinutes(1)},ct);
            var unknown=Assert.Single(await reopened.LoadAsync(ct)).PublicationFor(results[0].CommitSha,target)!;
            Assert.Equal(CommitPublicationState.Published,unknown.State);
            Assert.NotNull(unknown.InvalidatedAt);
            await reopened.RecordPublicationAsync(root,results[0].CommitSha,results[0].Result with {CheckedAt=now.AddMinutes(2)},ct);
            Assert.Null(Assert.Single(await reopened.LoadAsync(ct)).PublicationFor(results[0].CommitSha,target)?.InvalidatedAt);
        }finally{if(Directory.Exists(folder))Directory.Delete(folder,true);}
    }

    [Fact]
    public async Task ExistingCatalogWithoutDisplayNameUsesFolderName()
    {
        var ct=TestContext.Current.CancellationToken;
        var folder=Path.Combine(Path.GetTempPath(),Guid.NewGuid().ToString("N"));
        var file=Path.Combine(folder,"projects.json");
        var root=Path.Combine(folder,"repository");
        try {
            Directory.CreateDirectory(folder);
            await File.WriteAllTextAsync(file,System.Text.Json.JsonSerializer.Serialize(new[]{new{repositoryPath=root}}),ct);
            var project=Assert.Single(await new JsonDesktopProjectCatalog(file).LoadAsync(ct));
            Assert.Equal(root,project.RepositoryPath);
            Assert.Equal("repository",project.Name);
            Assert.Null(project.DisplayName);
        } finally {if(Directory.Exists(folder))Directory.Delete(folder,true);}
    }

    [Fact]
    public async Task DisplayNameIsLocalAndPreservesRepositoryDestinationAndPublicationEvidence()
    {
        var ct=TestContext.Current.CancellationToken;
        var folder=Path.Combine(Path.GetTempPath(),Guid.NewGuid().ToString("N"));
        var file=Path.Combine(folder,"projects.json");
        var root=Path.Combine(folder,"api");
        var other=Path.Combine(folder,"other","api");
        var target=ServerProfilePolicy.Create("prod","Prod","ftp.example.test",21,"user","/","private-reference",ServerTransportKind.Ftps);
        var sha=new string('a',40);
        var evidence=new CommitPublicationResult(CommitPublicationState.Published,1,0,0,0,ServerTargetIdentity.Fingerprint(target),DateTimeOffset.UtcNow);
        try {
            var store=new JsonDesktopProjectCatalog(file);
            await store.RememberAsync(root,ct);
            await store.RememberAsync(other,ct);
            await store.BindAsync(root,target,true,ct,["docs"]);
            await store.RecordBranchAsync(root,"main",1,2,ct);
            await store.RecordPublicationAsync(root,sha,evidence,ct);
            var original=(await store.LoadAsync(ct)).Single(x=>x.RepositoryPath==root);
            Assert.Equal("api",original.Name);
            Assert.Null(original.DisplayName);
            await store.SaveProjectSettingsAsync(root,null,true,["docs"],null,ct,displayName:"  تک‌سی API  ");
            var records=await new JsonDesktopProjectCatalog(file).LoadAsync(ct);
            var renamed=records.Single(x=>x.RepositoryPath==root);
            Assert.Equal("تک‌سی API",renamed.Name);
            Assert.Equal("api",records.Single(x=>x.RepositoryPath==other).Name);
            Assert.Equal(root,renamed.RepositoryPath);
            Assert.Equal(original.TargetFingerprint,renamed.TargetFingerprint);
            Assert.Equal(original.GitSummary,renamed.GitSummary);
            Assert.Equal(evidence,renamed.PublicationFor(sha,target));
            Assert.True(renamed.MatchesProjectSettings(original,null,true,["docs"],null,[],"تک‌سی API"));
            Assert.False(renamed.MatchesProjectSettings(original,null,true,["docs"],null,[],"Wrong"));
            await store.SaveProjectSettingsAsync(root,null,true,["docs"],null,ct);
            Assert.Equal("تک‌سی API",(await store.LoadAsync(ct)).Single(x=>x.RepositoryPath==root).Name);
            await Assert.ThrowsAsync<ArgumentException>(()=>store.SaveProjectSettingsAsync(root,null,true,["docs"],null,ct,displayName:"two\nlines"));
            await Assert.ThrowsAsync<ArgumentException>(()=>store.SaveProjectSettingsAsync(root,null,true,["docs"],null,ct,displayName:new string('a',121)));
            await store.SaveProjectSettingsAsync(root,null,true,["docs"],null,ct,displayName:" ");
            var restored=(await store.LoadAsync(ct)).Single(x=>x.RepositoryPath==root);
            Assert.Equal("api",restored.Name);
            Assert.Null(restored.DisplayName);
            Assert.Equal(evidence,restored.PublicationFor(sha,target));
        } finally {if(Directory.Exists(folder))Directory.Delete(folder,true);}
    }

    [Fact]
    public async Task AssignGroupPreservesExactProjectIdentitySettingsEvidenceAndOrderAcrossReloads()
    {
        var ct=TestContext.Current.CancellationToken;
        var folder=Path.Combine(Path.GetTempPath(),Guid.NewGuid().ToString("N"));
        var file=Path.Combine(folder,"projects.json");
        var a=Path.Combine(folder,"api");var b=Path.Combine(folder,"other","api");var c=Path.Combine(folder,"client");
        var target=ServerProfilePolicy.Create("prod","Prod","ftp.example.test",21,"user","/","private-reference",ServerTransportKind.Ftps);
        var sha=new string('a',40);var icon=new string('a',64)+".png";
        var rule=ProjectTestRule.Normalize(new ProjectTestRule("rule","Node tests",ProjectTestRunner.Node,".","tests",[".test.js"],null));
        var evidence=new CommitPublicationResult(CommitPublicationState.Published,1,0,2,0,ServerTargetIdentity.Fingerprint(target),DateTimeOffset.UtcNow);
        try{
            var store=new JsonDesktopProjectCatalog(file);
            await store.RememberAsync(a,ct);await store.RememberAsync(b,ct);await store.RememberAsync(c,ct);
            await store.SaveProjectSettingsAsync(a,target,true,["docs"],icon,ct,[rule],"تک‌سی API");
            await store.RecordBranchAsync(a,"main",1,2,ct);
            await store.RecordPublicationAsync(a,sha,evidence,ct);
            var before=await store.LoadAsync(ct);
            await store.AssignGroupAsync([a,b,a+Path.DirectorySeparatorChar],"  Team A  ",ct);
            var reopened=new JsonDesktopProjectCatalog(file);
            var grouped=await reopened.LoadAsync(ct);
            Assert.Equal(before.Select(p=>p.RepositoryPath),grouped.Select(p=>p.RepositoryPath));
            foreach(var project in before)
            {
                var expected=project with{GroupName=project.RepositoryPath==c?null:"Team A"};
                Assert.Equal(System.Text.Json.JsonSerializer.Serialize(expected),System.Text.Json.JsonSerializer.Serialize(grouped.Single(p=>p.RepositoryPath==project.RepositoryPath)));
            }
            await reopened.AssignGroupAsync([c],"team a",ct);
            Assert.All(await reopened.LoadAsync(ct),p=>Assert.Equal("Team A",p.GroupName));
            await reopened.AssignGroupAsync([b],"Other team",ct);
            await reopened.AssignGroupAsync([a,c],null,ct);
            var moved=await new JsonDesktopProjectCatalog(file).LoadAsync(ct);
            Assert.Null(moved.Single(p=>p.RepositoryPath==a).GroupName);
            Assert.Null(moved.Single(p=>p.RepositoryPath==c).GroupName);
            Assert.Equal("Other team",moved.Single(p=>p.RepositoryPath==b).GroupName);
            Assert.Equal(evidence,moved.Single(p=>p.RepositoryPath==a).PublicationFor(sha,target));
            await reopened.SaveProjectSettingsAsync(b,null,false,[],null,ct,displayName:"Another title");
            Assert.Equal("Other team",(await reopened.LoadAsync(ct)).Single(p=>p.RepositoryPath==b).GroupName);
        }finally{if(Directory.Exists(folder))Directory.Delete(folder,true);}
    }

    [Fact]
    public async Task LegacyCatalogAndInvalidGroupBatchAreHandledWithoutPartialWrites()
    {
        var ct=TestContext.Current.CancellationToken;
        var folder=Path.Combine(Path.GetTempPath(),Guid.NewGuid().ToString("N"));var file=Path.Combine(folder,"projects.json");
        var root=Path.Combine(folder,"repo");
        try{
            Directory.CreateDirectory(folder);
            await File.WriteAllTextAsync(file,System.Text.Json.JsonSerializer.Serialize(new[]{new{repositoryPath=root}}),ct);
            var store=new JsonDesktopProjectCatalog(file);
            Assert.Null(Assert.Single(await store.LoadAsync(ct)).GroupName);
            var original=await File.ReadAllTextAsync(file,ct);
            await Assert.ThrowsAsync<InvalidOperationException>(()=>store.AssignGroupAsync([root,Path.Combine(folder,"missing")],"Team",ct));
            await Assert.ThrowsAsync<ArgumentException>(()=>store.AssignGroupAsync([root],"one\ntwo",ct));
            await Assert.ThrowsAsync<ArgumentException>(()=>store.AssignGroupAsync([],"Team",ct));
            await Assert.ThrowsAsync<ArgumentException>(()=>store.AssignGroupAsync([root],"Ungrouped",ct));
            Assert.Equal(original,await File.ReadAllTextAsync(file,ct));
            await store.AssignGroupAsync([root],"تیم",ct);
            Assert.Equal("تیم",Assert.Single(await store.LoadAsync(ct)).GroupName);
            await store.AssignGroupAsync([root],"  ",ct);
            Assert.Null(Assert.Single(await store.LoadAsync(ct)).GroupName);
        }finally{if(Directory.Exists(folder))Directory.Delete(folder,true);}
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


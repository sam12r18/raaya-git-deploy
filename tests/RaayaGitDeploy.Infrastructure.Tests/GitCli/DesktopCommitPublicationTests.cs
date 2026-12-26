using System.Text;
using RaayaGitDeploy.Core.Deployment;
using RaayaGitDeploy.Infrastructure.GitCli;

namespace RaayaGitDeploy.Infrastructure.Tests.GitCli;

public sealed class DesktopCommitPublicationTests
{
    [Theory]
    [InlineData(true, false, CommitPublicationState.Published)]
    [InlineData(false, false, CommitPublicationState.Partial)]
    [InlineData(false, true, CommitPublicationState.Unknown)]
    public async Task CompareExactCommitAndMappedDestination(bool secondMatches, bool unavailable, CommitPublicationState expected)
    {
        var ct=TestContext.Current.CancellationToken;
        var root=Path.Combine(Path.GetTempPath(), $"rgd-compare-{Guid.NewGuid():N}");
        Directory.CreateDirectory(root);
        var runner=new GitProcessRunner();
        async Task<string> Git(params string[] args)
        {
            var result=await runner.RunAsync(root,args,ct);
            Assert.True(result.ExitCode==0,result.StandardError);
            return result.StandardOutput.Trim();
        }
        try
        {
            await Git("init","-b","main");
            await Git("config","user.name","Test");
            await Git("config","user.email","test@example.invalid");
            await Git("config","commit.gpgsign","false");
            Directory.CreateDirectory(Path.Combine(root,"app"));
            Directory.CreateDirectory(Path.Combine(root,"tools"));
            await File.WriteAllBytesAsync(Path.Combine(root,"app","x.bin"),[1,2,3],ct);
            await File.WriteAllBytesAsync(Path.Combine(root,"app","y.bin"),[4,5,6],ct);
            await File.WriteAllTextAsync(Path.Combine(root,"app",".env"),"test-only",ct);
            await File.WriteAllTextAsync(Path.Combine(root,"tools","note.txt"),"unmapped",ct);
            await Git("add",".");
            await Git("commit","-m","original");
            var sha=await Git("rev-parse","HEAD");
            await File.WriteAllBytesAsync(Path.Combine(root,"app","x.bin"),[9,9,9],ct);
            await Git("add","app/x.bin");
            await Git("commit","-m","newer");
            var profile=new ServerProfile("target","test","example.invalid",21,"user","/home",ServerAuthenticationMode.ExternalCredentialReference,"test",ServerTransportKind.Ftp,[new("app","/home/site")]);
            var remote=new FakeReader(new Dictionary<string,RemoteBlobRead>{
                ["/home/site/x.bin"]=new(RemoteBlobReadKind.Content,[1,2,3]),
                ["/home/site/y.bin"]=unavailable?new(RemoteBlobReadKind.Unknown,null):new(RemoteBlobReadKind.Content,secondMatches?[4,5,6]:[4,5,9])
            });
            var actual=await new DesktopCommitPublicationService(new GitRepositoryService(runner),remote).CompareAsync(root,sha,profile,ct);
            Assert.Equal(expected,actual.State);
            Assert.Equal(2,actual.Skipped);
            Assert.Equal(new[]{"/home/site/x.bin","/home/site/y.bin"},remote.Paths.Order());
            Assert.Equal(ServerTargetIdentity.Fingerprint(profile),actual.TargetFingerprint);
            Assert.Equal(new byte[]{9,9,9},await File.ReadAllBytesAsync(Path.Combine(root,"app","x.bin"),ct));
        }
        finally
        {
            foreach(var file in Directory.EnumerateFiles(root,"*",SearchOption.AllDirectories)) File.SetAttributes(file,FileAttributes.Normal);
            Directory.Delete(root,true);
        }
    }

    [Fact]
    public async Task SuccessfulUploadRechecksSelectedCommitVersionsAndPersistsDestinationBoundEvidence()
    {
        var ct=TestContext.Current.CancellationToken;
        var folder=Path.Combine(Path.GetTempPath(), $"rgd-post-upload-{Guid.NewGuid():N}");
        var root=Path.Combine(folder,"repo");Directory.CreateDirectory(root);
        var runner=new GitProcessRunner();
        async Task<string> Git(params string[] args)
        {
            var result=await runner.RunAsync(root,args,ct);
            Assert.True(result.ExitCode==0,result.StandardError);return result.StandardOutput.Trim();
        }
        try
        {
            await Git("init","-b","main");await Git("config","user.name","Test");await Git("config","user.email","test@example.invalid");
            await File.WriteAllBytesAsync(Path.Combine(root,"x.bin"),[1,2,3],ct);
            await File.WriteAllBytesAsync(Path.Combine(root,"y.bin"),[4,5,6],ct);
            await Git("add",".");await Git("commit","-m","first");
            var first=await Git("rev-parse","HEAD");
            await File.WriteAllBytesAsync(Path.Combine(root,"x.bin"),[7,8,9],ct);
            await Git("add","x.bin");await Git("commit","-m","second");
            var second=await Git("rev-parse","HEAD");
            var target=new ServerProfile("target","test","example.invalid",21,"user","/home",ServerAuthenticationMode.ExternalCredentialReference,"test",ServerTransportKind.Ftp);
            var fingerprint=ServerTargetIdentity.Fingerprint(target);
            var catalog=new JsonDesktopProjectCatalog(Path.Combine(folder,"projects.json"));
            await catalog.RememberAsync(root,ct);await catalog.BindAsync(root,target,false,ct);
            var existing=new CommitPublicationResult(CommitPublicationState.Published,1,0,0,0,fingerprint,DateTimeOffset.UtcNow);
            await catalog.RecordPublicationAsync(root,first,existing,ct);
            await catalog.InvalidatePublicationsAsync(root,fingerprint,ct);
            var remote=new FakeReader(new Dictionary<string,RemoteBlobRead>{
                ["/home/x.bin"]=new(RemoteBlobReadKind.Content,[7,8,9]),
                ["/home/y.bin"]=new(RemoteBlobReadKind.Content,[4,5,6])
            });
            var service=new DesktopCommitPublicationService(new GitRepositoryService(runner),remote);
            var transfer=new DeploymentResult([new(new(DeploymentOperationKind.Upload,Path.Combine(root,"x.bin"),"/home/x.bin"),DeploymentItemStatus.Succeeded)]);
            var result=await service.VerifyAfterUploadAsync(root,[first,second,second],target,transfer,catalog,ct);
            Assert.Equal(2,result.Count);
            var stored=(await new JsonDesktopProjectCatalog(Path.Combine(folder,"projects.json")).LoadAsync(ct)).Single();
            Assert.Equal(CommitPublicationState.Published,stored.PublicationFor(first,target)?.State);
            Assert.Equal(1,stored.PublicationFor(first,target)?.Superseded);
            Assert.Equal(CommitPublicationState.Published,stored.PublicationFor(second,target)?.State);
            Assert.Equal(2,remote.Paths.Count);
            Assert.Null(stored.PublicationFor(second,target with{RemoteRoot="/other"}));
            await Assert.ThrowsAsync<InvalidOperationException>(()=>service.VerifyAfterUploadAsync(root,[first],target,transfer,catalog,ct,uploadedHead:first));
            Assert.Equal(2,remote.Paths.Count);
            Assert.Empty(await service.VerifyAfterUploadAsync(root,[second],target,transfer with{Stopped=true},catalog,ct));
            Assert.Equal(2,remote.Paths.Count);
        }
        finally
        {
            foreach(var file in Directory.EnumerateFiles(folder,"*",SearchOption.AllDirectories))File.SetAttributes(file,FileAttributes.Normal);
            Directory.Delete(folder,true);
        }
    }

    [Fact]
    public async Task EffectiveProjectDestinationVerificationPersistsAcrossCatalogReopenAndBranchRefresh()
    {
        var ct=TestContext.Current.CancellationToken;
        var folder=Path.Combine(Path.GetTempPath(),$"rgd-scoped-check-{Guid.NewGuid():N}");
        var root=Path.Combine(folder,"repo");Directory.CreateDirectory(root);
        var runner=new GitProcessRunner();
        async Task<string> Git(params string[] args)
        {
            var result=await runner.RunAsync(root,args,ct);
            Assert.True(result.ExitCode==0,result.StandardError);return result.StandardOutput.Trim();
        }
        try
        {
            await Git("init","-b","main");await Git("config","user.name","Test");await Git("config","user.email","test@example.invalid");
            await File.WriteAllBytesAsync(Path.Combine(root,"x.bin"),[1,2],ct);
            await Git("add",".");await Git("commit","-m","fixture");
            var sha=await Git("rev-parse","HEAD");
            var raw=ServerProfilePolicy.Create("target","Test","example.invalid",21,"user","/legacy","ref",ServerTransportKind.Ftp);
            var target=DesktopProjectEntry.WithProjectDestination(raw,"/project",[new(".","/project")]);
            var file=Path.Combine(folder,"projects.json");
            var catalog=new JsonDesktopProjectCatalog(file);
            await catalog.RememberAsync(root,ct);await catalog.BindAsync(root,target,false,ct);
            var remote=new FakeReader(new Dictionary<string,RemoteBlobRead>{["/project/x.bin"]=new(RemoteBlobReadKind.Content,[1,2])});
            var service=new DesktopCommitPublicationService(new GitRepositoryService(runner),remote);
            var checks=await service.VerifySelectedAsync(root,[sha],target,catalog,ct);
            Assert.Equal(CommitPublicationState.Published,Assert.Single(checks).Result.State);
            // Real Fetch/Pull against a temporary LOCAL bare repository, never a network host.
            var origin=Path.Combine(folder,"origin.git");
            var peer=Path.Combine(folder,"peer");
            async Task GitAt(string directory,params string[] args)
            {
                var result=await runner.RunAsync(directory,args,ct);
                Assert.True(result.ExitCode==0,result.StandardError);
            }
            await GitAt(folder,"init","--bare","-b","main",origin);
            await Git("remote","add","origin",origin);await Git("push","-u","origin","main");
            await GitAt(folder,"clone",origin,peer);
            await GitAt(peer,"config","user.name","Test");await GitAt(peer,"config","user.email","test@example.invalid");
            await GitAt(peer,"config","commit.gpgsign","false");
            await File.WriteAllTextAsync(Path.Combine(peer,"new.txt"),"next local fixture",ct);
            await GitAt(peer,"add",".");await GitAt(peer,"commit","-m","next");await GitAt(peer,"push","origin","main");
            await Git("fetch","origin");
            var reopened=new JsonDesktopProjectCatalog(file);
            await reopened.RememberAsync(root,ct);
            await reopened.RecordBranchAsync(root,"main",0,1,ct);
            var saved=Assert.Single(await reopened.LoadAsync(ct));
            var reloadedTarget=Assert.IsType<ServerProfile>(saved.ResolveTarget([raw]));
            Assert.Equal(CommitPublicationState.Published,saved.PublicationFor(sha,reloadedTarget)?.State);
            await Git("pull","--ff-only");
            Assert.NotEqual(sha,await Git("rev-parse","HEAD"));
            await reopened.RecordBranchAsync(root,"main",0,0,ct);
            saved=Assert.Single(await new JsonDesktopProjectCatalog(file).LoadAsync(ct));
            Assert.Equal(CommitPublicationState.Published,saved.PublicationFor(sha,reloadedTarget)?.State);
            await Assert.ThrowsAsync<InvalidOperationException>(()=>service.VerifySelectedAsync(root,[sha],raw,reopened,ct));
            Assert.All(remote.Paths,p=>Assert.Equal("/project/x.bin",p));
        }
        finally
        {
            foreach(var file in Directory.EnumerateFiles(folder,"*",SearchOption.AllDirectories))File.SetAttributes(file,FileAttributes.Normal);
            Directory.Delete(folder,true);
        }
    }

    [Fact]
    public async Task UnboundOrChangedDestinationCannotTriggerPostUploadRead()
    {
        var ct=TestContext.Current.CancellationToken;
        var folder=Path.Combine(Path.GetTempPath(), $"rgd-post-upload-{Guid.NewGuid():N}");
        var root=Path.Combine(folder,"repo");Directory.CreateDirectory(root);
        try{
            var target=new ServerProfile("target","test","example.invalid",21,"user","/home",ServerAuthenticationMode.ExternalCredentialReference,"test",ServerTransportKind.Ftp);
            var catalog=new JsonDesktopProjectCatalog(Path.Combine(folder,"projects.json"));
            await catalog.RememberAsync(root,ct);await catalog.BindAsync(root,target with{RemoteRoot="/other"},false,ct);
            var remote=new FakeReader([]);
            var service=new DesktopCommitPublicationService(new GitRepositoryService(new GitProcessRunner()),remote);
            var transfer=new DeploymentResult([new(new(DeploymentOperationKind.Upload,Path.Combine(root,"x.bin"),"/home/x.bin"),DeploymentItemStatus.Succeeded)]);
            await Assert.ThrowsAsync<InvalidOperationException>(()=>service.VerifyAfterUploadAsync(root,[new string('a',40)],target,transfer,catalog,ct));
            Assert.Empty(remote.Paths);
        }finally{Directory.Delete(folder,true);}
    }

    [Fact]
    public async Task ManualVerificationUpdatesExactSavedTargetAndExplainsUnknown()
    {
        var ct=TestContext.Current.CancellationToken;
        var folder=Path.Combine(Path.GetTempPath(), $"rgd-manual-{Guid.NewGuid():N}");
        var root=Path.Combine(folder,"repo");Directory.CreateDirectory(root);
        var runner=new GitProcessRunner();
        async Task<string> Git(params string[] args)
        {
            var result=await runner.RunAsync(root,args,ct);
            Assert.True(result.ExitCode==0,result.StandardError);return result.StandardOutput.Trim();
        }
        try
        {
            await Git("init","-b","main");await Git("config","user.name","Test");await Git("config","user.email","test@example.invalid");
            await File.WriteAllBytesAsync(Path.Combine(root,"x.bin"),[1,2],ct);
            await Git("add",".");await Git("commit","-m","fixture");
            var sha=await Git("rev-parse","HEAD");
            var target=new ServerProfile("target","test","example.invalid",21,"user","/",ServerAuthenticationMode.ExternalCredentialReference,"test",ServerTransportKind.Ftps);
            var catalog=new JsonDesktopProjectCatalog(Path.Combine(folder,"projects.json"));
            await catalog.RememberAsync(root,ct);await catalog.BindAsync(root,target,false,ct);
            var unavailable=new FakeReader(new Dictionary<string,RemoteBlobRead>{["/x.bin"]=new(RemoteBlobReadKind.Unknown,null)});
            var checks=await new DesktopCommitPublicationService(new GitRepositoryService(runner),unavailable)
                .VerifySelectedAsync(root,[sha],target,catalog,ct);
            Assert.Equal(CommitPublicationState.Unknown,checks[0].Result.State);
            Assert.Contains("could not",checks[0].Result.Detail,StringComparison.OrdinalIgnoreCase);
            var published=new FakeReader(new Dictionary<string,RemoteBlobRead>{["/x.bin"]=new(RemoteBlobReadKind.Content,[1,2])});
            checks=await new DesktopCommitPublicationService(new GitRepositoryService(runner),published)
                .VerifySelectedAsync(root,[sha],target with {DisplayName="renamed"},catalog,ct);
            Assert.Equal(CommitPublicationState.Published,checks[0].Result.State);
            Assert.Equal(CommitPublicationState.Published,(await catalog.LoadAsync(ct)).Single().PublicationFor(sha,target)?.State);
        }
        finally
        {
            foreach(var file in Directory.EnumerateFiles(folder,"*",SearchOption.AllDirectories))File.SetAttributes(file,FileAttributes.Normal);
            Directory.Delete(folder,true);
        }
    }

    [Fact]
    public void FtpListingMatchesExactBasenameWhenServerUsesDifferentAbsolutePrefix()
    {
        var remote=new FluentFTP.FtpListItem {FullName="/physical/home/site/x.bin",Name="x.bin",Type=FluentFTP.FtpObjectType.File};
        Assert.Same(remote,RaayaGitDeploy.Infrastructure.Deployment.FtpPublicationListing.FindExactFile("/site/x.bin",[remote]));
        Assert.Null(RaayaGitDeploy.Infrastructure.Deployment.FtpPublicationListing.FindExactFile("/site/X.bin",[remote]));
        Assert.Null(RaayaGitDeploy.Infrastructure.Deployment.FtpPublicationListing.FindExactFile("/site/x.bin",[remote,remote]));
    }


    [Fact]
    public async Task CurrentHeadCheckoutBytesRecognizeWindowsLineEndingsAndNewerVersions()
    {
        var ct=TestContext.Current.CancellationToken;
        var folder=Path.Combine(Path.GetTempPath(), $"rgd-current-versions-{Guid.NewGuid():N}");
        var root=Path.Combine(folder,"repo");Directory.CreateDirectory(root);
        var runner=new GitProcessRunner();
        async Task<string> Git(params string[] args)
        {
            var result=await runner.RunAsync(root,args,ct);
            Assert.True(result.ExitCode==0,result.StandardError);return result.StandardOutput.Trim();
        }
        try
        {
            await Git("init","-b","main");await Git("config","user.name","Test");await Git("config","user.email","test@example.invalid");
            await File.WriteAllTextAsync(Path.Combine(root,".gitattributes"),"*.txt text eol=crlf\n",ct);
            Directory.CreateDirectory(Path.Combine(root,"app")); Directory.CreateDirectory(Path.Combine(root,"docs"));
            await File.WriteAllTextAsync(Path.Combine(root,"app","x.txt"),"old\r\nline\r\n",ct);
            await File.WriteAllTextAsync(Path.Combine(root,"app","y.txt"),"stable\r\nline\r\n",ct);
            await File.WriteAllTextAsync(Path.Combine(root,"docs","note.txt"),"unmapped\r\n",ct);
            await Git("add",".");await Git("commit","-m","first");
            var first=await Git("rev-parse","HEAD");
            await File.WriteAllTextAsync(Path.Combine(root,"app","x.txt"),"newer\r\nline\r\n",ct);
            await Git("add","app/x.txt");await Git("commit","-m","second");
            var second=await Git("rev-parse","HEAD");
            var profile=new ServerProfile("target","test","example.invalid",21,"user","/home",ServerAuthenticationMode.ExternalCredentialReference,"test",ServerTransportKind.Ftps,[new("app","/home/site")]);
            var remote=new FakeReader(new Dictionary<string,RemoteBlobRead>{
                ["/home/site/x.txt"]=new(RemoteBlobReadKind.Content,await File.ReadAllBytesAsync(Path.Combine(root,"app","x.txt"),ct)),
                ["/home/site/y.txt"]=new(RemoteBlobReadKind.Content,await File.ReadAllBytesAsync(Path.Combine(root,"app","y.txt"),ct))
            });
            var catalog=new JsonDesktopProjectCatalog(Path.Combine(folder,"projects.json"));
            await catalog.RememberAsync(root,ct);await catalog.BindAsync(root,profile,false,ct);
            var service=new DesktopCommitPublicationService(new GitRepositoryService(runner),remote);
            var result=await service.VerifySelectedAsync(root,[first,second],profile,catalog,ct);
            Assert.Equal(CommitPublicationState.Published,result[0].Result.State);
            Assert.Equal(CommitPublicationState.Published,result[1].Result.State);
            Assert.Equal(2,result[0].Result.Skipped); // attributes and docs are intentionally unmapped
            Assert.Equal(1,result[0].Result.Superseded);
            Assert.Equal(2,result[0].Result.CheckoutMatches);
            Assert.Equal(second,result[0].Result.ComparedHead);
            Assert.Contains("newer version", result[0].Result.Detail);
            Assert.Equal(0,result[1].Result.Superseded);
            Assert.Equal(1,result[1].Result.CheckoutMatches);
            // A genuinely dirty local file is not accepted as a committed deployment version.
            await File.WriteAllTextAsync(Path.Combine(root,"app","x.txt"),"uncommitted\r\n",ct);
            var dirty=new FakeReader(new Dictionary<string,RemoteBlobRead>{
                ["/home/site/x.txt"]=new(RemoteBlobReadKind.Content,await File.ReadAllBytesAsync(Path.Combine(root,"app","x.txt"),ct)),
                ["/home/site/y.txt"]=new(RemoteBlobReadKind.Content,await File.ReadAllBytesAsync(Path.Combine(root,"app","y.txt"),ct))
            });
            var mismatch=await new DesktopCommitPublicationService(new GitRepositoryService(runner),dirty).CompareAsync(root,second,profile,ct);
            Assert.Equal(CommitPublicationState.NotPublished,mismatch.State);
            Assert.Equal(1,mismatch.Different);
            Assert.All(remote.Paths,p=>Assert.StartsWith("/home/site/",p));
        }
        finally
        {
            foreach(var file in Directory.EnumerateFiles(folder,"*",SearchOption.AllDirectories)) File.SetAttributes(file,FileAttributes.Normal);
            Directory.Delete(folder,true);
        }
    }

    [Fact]
    public void LegacyNegativeEvidenceReturnsUnknownUntilCorrectedHostCheck()
    {
        var target=new ServerProfile("target","test","example.invalid",21,"user","/",ServerAuthenticationMode.ExternalCredentialReference,"test",ServerTransportKind.Ftps);
        var sha=new string('a',40);
        var legacy=new CommitPublicationResult(CommitPublicationState.NotPublished,0,1,0,0,ServerTargetIdentity.Fingerprint(target),DateTimeOffset.UtcNow);
        var project=new DesktopProjectEntry(Path.GetTempPath(),Publications:[new(sha,legacy)]);
        Assert.Null(project.PublicationFor(sha,target));
        var current=legacy with{ComparedHead=sha};
        Assert.Equal(current,(project with{Publications=[new(sha,current)]}).PublicationFor(sha,target));
    }

    [Fact]
    public void LiteralProjectRulesSkipUploadsAndDeletesButNotSimilarlyNamedPaths()
    {
        var root=Path.GetFullPath(Path.Combine(Path.GetTempPath(),"project-exclusions"));
        var profile=new ServerProfile("target","test","example.invalid",21,"user","/",ServerAuthenticationMode.ExternalCredentialReference,"test",ServerTransportKind.Ftps,[new(".","/site")]);
        var rules=ProjectPathExclusions.Normalize(["docs\\","tests/","config/local.json","DOCS"]);
        Assert.Equal(3,rules.Count);
        Assert.Equal("docs",ProjectPathExclusions.Match(rules,"docs/nested/readme.md"));
        Assert.Null(ProjectPathExclusions.Match(rules,"docs2/readme.md"));
        Assert.Null(ProjectPathExclusions.Match(rules,"config/local.json.bak"));
        var plan=new DeploymentPlanner().Plan(root,profile,[
            new("docs/readme.md",DeploymentQueueSource.GitSelection),
            new("tests/example.php",DeploymentQueueSource.GitSelection,Action:DeploymentQueueAction.Delete),
            new("docs2/page.php",DeploymentQueueSource.GitSelection),
            new("config/local.json",DeploymentQueueSource.GitSelection)
        ],true,rules);
        Assert.Equal(3,plan.Operations.Count(x=>x.ProjectExcluded&&x.Kind==DeploymentOperationKind.Skip&&x.RemotePath==""));
        Assert.Equal("/site/docs2/page.php",Assert.Single(plan.Operations,x=>x.Kind==DeploymentOperationKind.Upload).RemotePath);
        var results=plan.Operations.Select(op=>new DeploymentItemResult(op,op.ProjectExcluded?DeploymentItemStatus.Skipped:DeploymentItemStatus.Succeeded)).ToArray();
        Assert.True(new DeploymentResult(results).Succeeded);
        Assert.False(new DeploymentResult(results.Where(x=>x.Operation.ProjectExcluded).ToArray()).Succeeded);
    }

    [Theory]
    [InlineData("")]
    [InlineData("/docs")]
    [InlineData("C:\\docs")]
    [InlineData("../docs")]
    [InlineData("app/../docs")]
    [InlineData(".")]
    [InlineData("docs/*")]
    public void UnsafeProjectExclusionRulesFailClosed(string rule)=>Assert.Throws<ArgumentException>(()=>ProjectPathExclusions.Normalize([rule]));

    [Fact]
    public async Task ProjectExclusionsPersistInvalidateBadgesAndNeverReadExcludedHostPaths()
    {
        var ct=TestContext.Current.CancellationToken;
        var folder=Path.Combine(Path.GetTempPath(),$"rgd-exclusions-{Guid.NewGuid():N}");
        var root=Path.Combine(folder,"repo");Directory.CreateDirectory(root);
        var runner=new GitProcessRunner();
        async Task<string> Git(params string[] args)
        {
            var result=await runner.RunAsync(root,args,ct);
            Assert.True(result.ExitCode==0,result.StandardError);return result.StandardOutput.Trim();
        }
        try
        {
            await Git("init","-b","main");await Git("config","user.name","Test");await Git("config","user.email","test@example.invalid");
            Directory.CreateDirectory(Path.Combine(root,"docs"));Directory.CreateDirectory(Path.Combine(root,"tests"));
            await File.WriteAllBytesAsync(Path.Combine(root,"app.php"),[1,2],ct);
            await File.WriteAllTextAsync(Path.Combine(root,"docs","note.md"),"not deployed",ct);
            await File.WriteAllTextAsync(Path.Combine(root,"tests","test.php"),"not deployed",ct);
            await Git("add",".");await Git("commit","-m","fixture");var sha=await Git("rev-parse","HEAD");
            var target=new ServerProfile("target","test","example.invalid",21,"user","/",ServerAuthenticationMode.ExternalCredentialReference,"test",ServerTransportKind.Ftps);
            var catalog=new JsonDesktopProjectCatalog(Path.Combine(folder,"projects.json"));
            await catalog.RememberAsync(root,ct);await catalog.BindAsync(root,target,false,ct,["docs/","tests"]);
            var remote=new FakeReader(new Dictionary<string,RemoteBlobRead>{["/app.php"]=new(RemoteBlobReadKind.Content,[1,2])});
            var service=new DesktopCommitPublicationService(new GitRepositoryService(runner),remote);
            var observed=new List<PublicationPathProgress>();
            var results=await service.VerifySelectedAsync(root,[sha],target,catalog,ct,pathProgress:new InlinePathProgress(observed.Add));
            Assert.Equal(new[]{"app.php"},observed.Where(p=>p.Path is not null).Select(p=>p.Path));
            Assert.All(observed,p=>{Assert.Equal(1,p.Total);Assert.Equal(2,p.Skipped);Assert.Equal(1,p.CommitIndex);Assert.Equal(1,p.CommitCount);});
            Assert.Equal(1,observed[^1].Completed);Assert.Null(observed[^1].Path);
            Assert.Equal(CommitPublicationState.Published,results[0].Result.State);
            Assert.Equal(2,results[0].Result.PolicyExcluded);
            Assert.Equal(new[]{"/app.php"},remote.Paths);
            var saved=Assert.Single(await new JsonDesktopProjectCatalog(Path.Combine(folder,"projects.json")).LoadAsync(ct));
            Assert.Equal(new[]{"docs","tests"},saved.ExclusionRules());
            Assert.NotNull(saved.PublicationFor(sha,target));
            await catalog.BindAsync(root,target,false,ct,["docs","tests","app.php"]);
            Assert.Null((await catalog.LoadAsync(ct)).Single().PublicationFor(sha,target));
            var transfer=new DeploymentResult([new(new(DeploymentOperationKind.Skip,Path.Combine(root,"app.php"),"",ProjectPathExclusions.Reason("app.php"),true),DeploymentItemStatus.Skipped)]);
            observed.Clear();
            results=await service.VerifyAfterUploadAsync(root,[sha],target,transfer,catalog,ct,pathProgress:new InlinePathProgress(observed.Add));
            Assert.All(observed,p=>{Assert.Equal(0,p.Total);Assert.Null(p.Path);Assert.Equal(3,p.Skipped);});
            Assert.Equal(CommitPublicationState.Excluded,results[0].Result.State);
            Assert.Equal(3,results[0].Result.PolicyExcluded);
            Assert.Single(remote.Paths); // no extra host read
        }
        finally
        {
            foreach(var file in Directory.EnumerateFiles(folder,"*",SearchOption.AllDirectories))File.SetAttributes(file,FileAttributes.Normal);
            Directory.Delete(folder,true);
        }
    }

    private sealed class InlinePathProgress(Action<PublicationPathProgress> callback):IProgress<PublicationPathProgress>
    {
        public void Report(PublicationPathProgress value)=>callback(value);
    }

    private sealed class FakeReader(Dictionary<string,RemoteBlobRead> bytes):IRemoteBlobReader
    {
        public List<string> Paths {get;}=[];
        public Task<RemoteBlobRead> ReadBlobAsync(ServerProfile profile,string path,long expectedSize,CancellationToken ct)
        {
            Paths.Add(path);
            Assert.True(bytes.ContainsKey(path),"Unexpected remote access: "+path);
            return Task.FromResult(bytes[path]);
        }
    }
}

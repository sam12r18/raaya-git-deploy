using RaayaGitDeploy.Core.Git;
using RaayaGitDeploy.Infrastructure.GitCli;

namespace RaayaGitDeploy.Infrastructure.Tests.GitCli;

public sealed class ProjectTestRunTests
{
    private static readonly string Head = new('a',40), Old = new('b',40);
    private static ProjectTestRule NodeRule => new("node","Node tests",ProjectTestRunner.Node,".","tests",[".test.mjs"],null);
    private static ProjectTestRule PhpRule => new("php","Laravel tests",ProjectTestRunner.Laravel,".","tests",["Test.php"],null);
    private static string Temp() {var p=Path.Combine(Path.GetTempPath(),Guid.NewGuid().ToString("N"));Directory.CreateDirectory(Path.Combine(p,"tests"));return p;}

    [Fact]
    public async Task ChangedTestsAreDistinctExistingHeadFilesAndNoImplicitFullRun()
    {
        var root=Temp();try{
            File.WriteAllText(Path.Combine(root,"tests","first.test.mjs"),"");File.WriteAllText(Path.Combine(root,"tests","other.test.mjs"),"");
            var git=new FakeGit(root){Changes=[new("tests/first.test.mjs",GitChangeKind.Modified),new("tests/first.test.mjs",GitChangeKind.Added),new("tests/removed.test.mjs",GitChangeKind.Deleted),new("tests/no.txt",GitChangeKind.Modified),new("docs/first.test.mjs",GitChangeKind.Added)]};
            var service=new ProjectTestService(git,new FakeProcess());var plan=await service.PrepareAsync(git.Context,[Head,Old],NodeRule,false,CancellationToken.None);
            Assert.Equal(new[]{"tests/first.test.mjs"},plan.TestPaths);Assert.Single(plan.Commands);Assert.Equal("node",plan.Commands[0].Executable);Assert.Contains(Path.Combine(root,"tests","first.test.mjs"),plan.Commands[0].Arguments);Assert.DoesNotContain(plan.Commands[0].Arguments,x=>x.Contains("other.test.mjs"));
            git.Changes=[];await Assert.ThrowsAsync<InvalidOperationException>(()=>service.PrepareAsync(git.Context,[Head],NodeRule,false,CancellationToken.None));
            var full=await service.PrepareAsync(git.Context,[Head],NodeRule,true,CancellationToken.None);Assert.Equal(2,full.TestPaths.Count);Assert.True(full.FullSuite);
        }finally{Directory.Delete(root,true);}
    }

    [Fact]
    public async Task UnsafePathsDirtyCheckoutAndUnreachableCommitAreBlocked()
    {
        var root=Temp();try{
            File.WriteAllText(Path.Combine(root,"tests","first.test.mjs"),"");var git=new FakeGit(root){Changes=[new("tests/first.test.mjs",GitChangeKind.Modified)]};var process=new FakeProcess();var service=new ProjectTestService(git,process);
            await Assert.ThrowsAsync<InvalidOperationException>(()=>service.PrepareAsync(git.Context,[Head],NodeRule with{WorkingDirectory="../"},false,CancellationToken.None));
            await Assert.ThrowsAsync<InvalidOperationException>(()=>service.PrepareAsync(git.Context,[Head],NodeRule with{Suffixes=[".test.mjs; whoami"]},false,CancellationToken.None));
            git.Dirty=true;await Assert.ThrowsAsync<InvalidOperationException>(()=>service.PrepareAsync(git.Context,[Head],NodeRule,false,CancellationToken.None));git.Dirty=false;
            git.Reachable=false;await Assert.ThrowsAsync<InvalidOperationException>(()=>service.PrepareAsync(git.Context,[Old],NodeRule,false,CancellationToken.None));Assert.Equal(0,process.Calls);
        }finally{Directory.Delete(root,true);}
    }

    [Fact]
    public async Task LaravelRequiresExplicitTestingSqliteAndRejectsConflictingPhpunitOrCache()
    {
        var root=Temp();try{
            File.WriteAllText(Path.Combine(root,"artisan"),"");File.WriteAllText(Path.Combine(root,"tests","ExampleTest.php"),"");var git=new FakeGit(root){Changes=[new("tests/ExampleTest.php",GitChangeKind.Modified)]};var process=new FakeProcess();var service=new ProjectTestService(git,process);
            await Assert.ThrowsAsync<InvalidOperationException>(()=>service.PrepareAsync(git.Context,[Head],PhpRule,false,CancellationToken.None));
            File.WriteAllText(Path.Combine(root,".env.testing"),"APP_ENV=testing\nDB_CONNECTION=mysql\nDB_DATABASE=live\n");await Assert.ThrowsAsync<InvalidOperationException>(()=>service.PrepareAsync(git.Context,[Head],PhpRule,false,CancellationToken.None));
            File.WriteAllText(Path.Combine(root,".env.testing"),"APP_ENV=testing\nDB_CONNECTION=sqlite\nDB_DATABASE=:memory:\n");File.WriteAllText(Path.Combine(root,"phpunit.xml"),"<phpunit><php><env name='DB_DATABASE' value='production' force='true'/></php></phpunit>");await Assert.ThrowsAsync<InvalidOperationException>(()=>service.PrepareAsync(git.Context,[Head],PhpRule,false,CancellationToken.None));
            File.WriteAllText(Path.Combine(root,"phpunit.xml"),"<phpunit><php><env name='APP_ENV' value='testing'/><env name='DB_CONNECTION' value='sqlite'/><env name='DB_DATABASE' value=':memory:'/></php></phpunit>");Directory.CreateDirectory(Path.Combine(root,"bootstrap","cache"));File.WriteAllText(Path.Combine(root,"bootstrap","cache","config.php"),"");await Assert.ThrowsAsync<InvalidOperationException>(()=>service.PrepareAsync(git.Context,[Head],PhpRule,false,CancellationToken.None));File.Delete(Path.Combine(root,"bootstrap","cache","config.php"));
            var plan=await service.PrepareAsync(git.Context,[Head],PhpRule,false,CancellationToken.None);Assert.Equal("sqlite",plan.Commands[0].Environment["DB_CONNECTION"]);Assert.Equal(":memory:",plan.Commands[0].Environment["DB_DATABASE"]);Assert.Contains("artisan",plan.Commands[0].Arguments);Assert.Equal(0,process.Calls);
        }finally{Directory.Delete(root,true);}
    }

    [Fact]
    public async Task EvidenceIsHeadScopedAndNonzeroOrChangedContextIsNotPassed()
    {
        var root=Temp();try{File.WriteAllText(Path.Combine(root,"tests","first.test.mjs"),"");var git=new FakeGit(root){Changes=[new("tests/first.test.mjs",GitChangeKind.Modified)]};var proc=new FakeProcess();var service=new ProjectTestService(git,proc);var plan=await service.PrepareAsync(git.Context,[Old],NodeRule,false,CancellationToken.None);
            Assert.Equal(0,proc.Calls);var result=await service.ExecuteAsync(plan,null,CancellationToken.None);Assert.Equal(ProjectTestState.Passed,result.State);Assert.Equal(Head,result.TestedHead);Assert.Equal(new[]{Old},result.SelectedCommits);
            proc.Exit=7;result=await service.ExecuteAsync(plan,null,CancellationToken.None);Assert.Equal(ProjectTestState.Failed,result.State);Assert.Equal(7,result.ExitCode);
            proc.Exit=0;proc.After=()=>git.Dirty=true;result=await service.ExecuteAsync(plan,null,CancellationToken.None);Assert.Equal(ProjectTestState.Unverified,result.State);git.Dirty=false;
            git.Context=git.Context with{HeadSha=Old};await Assert.ThrowsAsync<InvalidOperationException>(()=>service.ExecuteAsync(plan,null,CancellationToken.None));
        }finally{Directory.Delete(root,true);}
    }

    [Fact]
    public async Task CatalogKeepsRuleAndEvidenceScopedToProjectHeadAndSelection()
    {
        var root=Temp();try{
            var catalog=new JsonDesktopProjectCatalog(Path.Combine(root,"projects.json"));var a=Path.Combine(root,"a");var b=Path.Combine(root,"b");
            await catalog.RememberAsync(a,CancellationToken.None);await catalog.RememberAsync(b,CancellationToken.None);
            await catalog.SaveTestRulesAsync(a,[NodeRule],CancellationToken.None);
            var time=DateTimeOffset.UtcNow;var rule=ProjectTestRule.Normalize(NodeRule);
            var run=new ProjectTestRunRecord(rule.Id,rule.Name,rule.Fingerprint,Head,[Old],false,time,time,ProjectTestState.Passed,0,["tests/first.test.mjs"],["node --test file"]);
            await catalog.RecordTestRunAsync(a,run,CancellationToken.None);
            var entries=await catalog.LoadAsync(CancellationToken.None);var entry=entries.Single(x=>x.RepositoryPath==a);
            Assert.Equal(ProjectTestState.Passed,entry.LastTestRun(Head,[Old])?.State);Assert.Null(entry.LastTestRun(Old,[Old]));Assert.Null(entry.LastTestRun(Head,[Head]));Assert.Empty(entries.Single(x=>x.RepositoryPath==b).ValidatedTestRules());
            await catalog.SaveTestRulesAsync(a,[NodeRule with{TestDirectory="other"}],CancellationToken.None);Assert.Null((await catalog.LoadAsync(CancellationToken.None)).Single(x=>x.RepositoryPath==a).LastTestRun(Head,[Old]));
            await Assert.ThrowsAsync<InvalidOperationException>(()=>catalog.RecordTestRunAsync(b,run,CancellationToken.None));
        }finally{Directory.Delete(root,true);}
    }

    [Fact]
    public async Task ActualNodeRunnerReportsExitAndNeverInvokesShell()
    {
        var root=Temp();try{
            var file=Path.Combine(root,"tests","test with space.test.mjs");
            File.WriteAllText(file,"import {test} from 'node:test'; import assert from 'node:assert/strict'; test('fixture',()=>{assert.equal(process.env.NODE_ENV,'test'); assert.equal(process.env.RGD_DUMMY_PRIVATE_VAR,undefined);}); ");
            var pathName=OperatingSystem.IsWindows()?"node.exe":"node";
            if(!(Environment.GetEnvironmentVariable("PATH")??"").Split(Path.PathSeparator).Any(x=>Path.IsPathFullyQualified(x.Trim('"'))&&File.Exists(Path.Combine(x.Trim('"'),pathName))))return;
            var proc=new ProjectTestProcess();var command=new ProjectTestCommand("node",["--test","--",file],root,new Dictionary<string,string>{{"NODE_ENV","test"}});
            using var timeout=new CancellationTokenSource(TimeSpan.FromSeconds(30));Environment.SetEnvironmentVariable("RGD_DUMMY_PRIVATE_VAR","synthetic-test");try{Assert.Equal(0,await proc.ExecuteAsync(command,null,timeout.Token));}finally{Environment.SetEnvironmentVariable("RGD_DUMMY_PRIVATE_VAR",null);}
            File.WriteAllText(file,"import {test} from 'node:test'; test('failed fixture',()=>{throw Error('failure')});");Assert.NotEqual(0,await proc.ExecuteAsync(command,null,timeout.Token));
        }finally{Directory.Delete(root,true);}
    }

    [Fact]
    public async Task CancellationIsRecordedWithoutFalsePass()
    {
        var root=Temp();try{File.WriteAllText(Path.Combine(root,"tests","first.test.mjs"),"");var git=new FakeGit(root){Changes=[new("tests/first.test.mjs",GitChangeKind.Modified)]};using var stop=new CancellationTokenSource();var proc=new FakeProcess{After=()=>throw new OperationCanceledException()};var service=new ProjectTestService(git,proc);var plan=await service.PrepareAsync(git.Context,[Head],NodeRule,false,CancellationToken.None);var run=await service.ExecuteAsync(plan,null,stop.Token);Assert.Equal(ProjectTestState.Cancelled,run.State);Assert.Null(run.ExitCode);}finally{Directory.Delete(root,true);}
    }

    [Fact]
    public async Task ActualGitCheckoutPreviewsAndExecutesOnlyCommittedFixtures()
    {
        var root=Temp();try{
            var ct=CancellationToken.None;var runner=new GitProcessRunner();
            async Task Git(params string[] args) {var result=await runner.RunAsync(root,args,ct);Assert.True(result.ExitCode==0,result.StandardError);}
            await Git("init");await Git("config","user.name","Test Fixture");await Git("config","user.email","fixture@example.test");
            File.WriteAllText(Path.Combine(root,"tests","first.test.mjs"),"import {test} from 'node:test'; test('first',()=>{});");
            File.WriteAllText(Path.Combine(root,"tests","second.test.mjs"),"import {test} from 'node:test'; test('second',()=>{});");
            await Git("add",".");await Git("commit","-m","test fixture");
            var repo=new GitRepositoryService(runner);var context=await repo.GetContextAsync(root,ct);var proc=new FakeProcess();var service=new ProjectTestService(repo,proc);
            var plan=await service.PrepareAsync(context,[context.HeadSha],NodeRule,false,ct);Assert.Equal(2,plan.TestPaths.Count);Assert.Equal(0,proc.Calls);
            var evidence=await service.ExecuteAsync(plan,null,ct);Assert.Equal(ProjectTestState.Passed,evidence.State);Assert.Single(plan.Commands);Assert.Equal(1,proc.Calls);
            File.WriteAllText(Path.Combine(root,"tests","first.test.mjs"),"dirty fixture");await Assert.ThrowsAsync<InvalidOperationException>(()=>service.ExecuteAsync(plan,null,ct));Assert.Equal(1,proc.Calls);
        }finally{
            // Git creates read-only objects on Windows. The fixture owns this unique temp directory.
            foreach(var file in Directory.EnumerateFiles(root,"*",SearchOption.AllDirectories))
                File.SetAttributes(file,File.GetAttributes(file)&~FileAttributes.ReadOnly);
            Directory.Delete(root,true);
        }
    }

    private sealed class FakeProcess : IProjectTestProcess
    {
        public int Calls,Exit;public Action? After;
        public Task<int> ExecuteAsync(ProjectTestCommand command,IProgress<string>? output,CancellationToken token){Calls++;After?.Invoke();return Task.FromResult(Exit);}
    }
    private sealed class FakeGit(string root) : IGitRepositoryService
    {
        public GitRepositoryContext Context {get;set;}=new(root,"main",Head);public bool Dirty,Reachable=true;public IReadOnlyList<GitChange> Changes=[];
        public Task<GitRepositoryContext> GetContextAsync(string path,CancellationToken token)=>Task.FromResult(Context);
        public Task<IReadOnlyList<GitWorkingTreeChange>> GetWorkingTreeChangesAsync(string path,CancellationToken token)=>Task.FromResult<IReadOnlyList<GitWorkingTreeChange>>(Dirty?[new("changed",GitChangeKind.Modified,null,false,true)]:[]);
        public Task<bool> IsAncestorAsync(string path,string ancestor,string descendant,CancellationToken token)=>Task.FromResult(Reachable);
        public Task<bool> IsSelectedHeadFileCleanAsync(string path,string head,string relative,CancellationToken token)=>Task.FromResult(true);
        public Task<IReadOnlyList<GitTreeEntry>> GetTreeEntriesAsync(string path,string sha,CancellationToken token)=>Task.FromResult<IReadOnlyList<GitTreeEntry>>(Directory.GetFiles(Path.Combine(path,"tests")).Select(file=>new GitTreeEntry(Path.GetRelativePath(path,file).Replace('\\','/'),"100644","blob")).ToArray());
        public Task<IReadOnlyList<GitChange>> GetCommitChangesAsync(string path,string sha,CancellationToken token)=>Task.FromResult(Changes);
        public Task<IReadOnlyList<GitChange>> GetChangesSinceAsync(string path,GitComparisonRequest request,CancellationToken token)=>Task.FromResult<IReadOnlyList<GitChange>>([]);
        public Task<string> GetDiffAsync(string path,string file,string? baseRef,CancellationToken token)=>Task.FromResult("");
        public Task<string> GetDiffAsync(string path,string file,string? baseRef,long max,CancellationToken token)=>Task.FromResult("");
    }
}

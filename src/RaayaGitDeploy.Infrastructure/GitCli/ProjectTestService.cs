using RaayaGitDeploy.Core.Git;

namespace RaayaGitDeploy.Infrastructure.GitCli;

public interface IProjectTestProcess
{
    Task<int> ExecuteAsync(ProjectTestCommand command,IProgress<string>? output,CancellationToken token);
}

public sealed class ProjectTestService(IGitRepositoryService git,IProjectTestProcess process)
{
    private const int MaxTestPaths=200;
    private static bool IsSha(string sha)=>sha.Length is 40 or 64&&sha.All(Uri.IsHexDigit);

    public async Task<ProjectTestPlan> PrepareAsync(GitRepositoryContext expected,IReadOnlyList<string> commits,ProjectTestRule rawRule,bool fullSuite,CancellationToken token)
    {
        var rule=ProjectTestRule.Normalize(rawRule);
        var selected=commits.Distinct(StringComparer.OrdinalIgnoreCase).OrderBy(x=>x,StringComparer.OrdinalIgnoreCase).ToArray();
        if(selected.Length is 0 or > 100||!IsSha(expected.HeadSha)||selected.Any(s=>!IsSha(s)))throw new InvalidOperationException("Select loaded commits with exact SHA values.");
        await RequireCleanAsync(expected,token);
        foreach(var selectedCommit in selected)
            if(!string.Equals(selectedCommit,expected.HeadSha,StringComparison.OrdinalIgnoreCase)&&!await git.IsAncestorAsync(expected.RootPath,selectedCommit,expected.HeadSha,token))
                throw new InvalidOperationException("A selected commit is not in the checked-out HEAD. Pull/switch explicitly before testing it.");
        var root=expected.RootPath;
        var working=TestPath.Resolve(root,rule.WorkingDirectory,true);
        var testDirectory=TestPath.Combine(rule.WorkingDirectory,rule.TestDirectory);
        _=TestPath.Resolve(root,testDirectory,true);
        var matches=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        bool IsCandidate(string path)=>TestPath.Within(testDirectory,path)&&rule.Suffixes.Any(s=>path.EndsWith(s,StringComparison.OrdinalIgnoreCase));
        if(fullSuite)
        {
            // Enumerate the committed tree, not arbitrary local files or ignored dependency directories.
            var candidates=(await git.GetTreeEntriesAsync(root,expected.HeadSha,token)).Where(entry=>entry.IsRegularFile&&IsCandidate(entry.Path)).Select(entry=>entry.Path).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
            if(candidates.Length>MaxTestPaths)throw new InvalidOperationException("Too many test files. Narrow the test directory or rule.");
            foreach(var relative in candidates)
            {
                token.ThrowIfCancellationRequested();
                _=TestPath.Resolve(root,relative,false);
                if(!await git.IsSelectedHeadFileCleanAsync(root,expected.HeadSha,relative,token))throw new InvalidOperationException($"Test file does not match HEAD: {relative}");
                matches.Add(relative);
            }
        }
        else
        {
            foreach(var commit in selected)
            foreach(var change in await git.GetCommitChangesAsync(root,commit,token))
            {
                token.ThrowIfCancellationRequested();
                if(change.Kind is not (GitChangeKind.Added or GitChangeKind.Modified or GitChangeKind.Renamed)||!IsCandidate(change.Path))continue;
                var path=TestPath.Normalize(change.Path,false);
                // A historical commit may have a test that is now deleted. Do not invent a file or run a replacement.
                if(!File.Exists(Path.Combine(root,path)))continue;
                _=TestPath.Resolve(root,path,false);
                if(!await git.IsSelectedHeadFileCleanAsync(root,expected.HeadSha,path,token))throw new InvalidOperationException($"Selected test is not a clean tracked file in HEAD: {path}");
                matches.Add(path);if(matches.Count>MaxTestPaths)throw new InvalidOperationException("Too many test files. Select fewer commits.");
            }
        }
        var paths=matches.OrderBy(x=>x,StringComparer.OrdinalIgnoreCase).ToArray();
        if(paths.Length==0)throw new InvalidOperationException(fullSuite?"No tracked tests matched this test rule.":"No changed tests match this rule in the checked-out HEAD. Choose Run full rule deliberately if needed.");
        var commands=new List<ProjectTestCommand>();string fingerprint="";
        if(rule.Runner==ProjectTestRunner.Laravel)
        {
            fingerprint=LaravelTestSafety.Check(root,rule.WorkingDirectory);
            foreach(var path in paths)commands.Add(new("php",["artisan","test",TestPath.Resolve(root,path,false)],working,LaravelTestSafety.Environment,root));
        }
        else if(rule.Runner==ProjectTestRunner.Node)
            commands.Add(new("node",["--test","--",..paths.Select(path=>TestPath.Resolve(root,path,false))],working,new Dictionary<string,string>{{"NODE_ENV","test"}},root));
        else
        {
            var target=TestPath.Combine(rule.WorkingDirectory,rule.DotNetTarget!);
            if(!await git.IsSelectedHeadFileCleanAsync(root,expected.HeadSha,target,token))throw new InvalidOperationException("The configured .NET test target must be tracked and clean in HEAD.");
            commands.Add(new("dotnet",["test",TestPath.Resolve(root,target,false),"--no-restore"],working,new Dictionary<string,string>{{"DOTNET_ENVIRONMENT","Testing"},{"ASPNETCORE_ENVIRONMENT","Testing"}},root));
        }
        await RequireCleanAsync(expected,token);
        return new(expected,selected,rule,fullSuite,paths,commands,fingerprint);
    }

    public async Task<ProjectTestRunRecord> ExecuteAsync(ProjectTestPlan approved,IProgress<string>? output,CancellationToken token)
    {
        // Recreate the plan immediately after confirmation. A changed HEAD, rule input or test configuration invalidates the consent.
        var current=await PrepareAsync(approved.Context,approved.SelectedCommits,approved.Rule,approved.FullSuite,token);
        if(!approved.TestPaths.SequenceEqual(current.TestPaths)||approved.Display!=current.Display||approved.SafetyFingerprint!=current.SafetyFingerprint||approved.Commands.Count!=current.Commands.Count||approved.Commands.Zip(current.Commands).Any(pair=>pair.First.WorkingDirectory!=pair.Second.WorkingDirectory))
            throw new InvalidOperationException("Test inputs changed after preview. Review the new plan.");
        var start=DateTimeOffset.UtcNow;var state=ProjectTestState.Passed;int? exit=0;
        try
        {
            foreach(var command in current.Commands)
            {
                token.ThrowIfCancellationRequested();await RequireCleanAsync(approved.Context,token);
                if(current.Rule.Runner==ProjectTestRunner.Laravel&&LaravelTestSafety.Check(current.Context.RootPath,current.Rule.WorkingDirectory)!=current.SafetyFingerprint)
                    throw new InvalidOperationException("Laravel testing configuration changed during the run.");
                output?.Report($"\r\n> {command.Display}\r\n");
                var code=await process.ExecuteAsync(command,output,token);
                if(code!=0){state=ProjectTestState.Failed;exit=code;break;}
            }
            try { await RequireCleanAsync(approved.Context,CancellationToken.None); if(current.Rule.Runner==ProjectTestRunner.Laravel&&LaravelTestSafety.Check(current.Context.RootPath,current.Rule.WorkingDirectory)!=current.SafetyFingerprint)throw new InvalidOperationException(); }
            catch(Exception){state=ProjectTestState.Unverified;output?.Report("\r\nCheckout or testing configuration changed; result is not attributable to the reviewed HEAD.\r\n");}
        }
        catch(OperationCanceledException){state=ProjectTestState.Cancelled;exit=null;output?.Report("\r\nTest run cancelled.\r\n");}
        catch(Exception ex){state=ProjectTestState.Unverified;exit=null;output?.Report($"\r\nTest run could not be verified: {ex.Message}\r\n");}
        return new(current.Rule.Id,current.Rule.Name,current.Rule.Fingerprint,approved.Context.HeadSha,approved.SelectedCommits,approved.FullSuite,start,DateTimeOffset.UtcNow,state,exit,current.TestPaths,current.Commands.Select(c=>c.Display).ToArray());
    }

    private async Task RequireCleanAsync(GitRepositoryContext expected,CancellationToken token)
    {
        if(await git.GetContextAsync(expected.RootPath,token)!=expected||(await git.GetWorkingTreeChangesAsync(expected.RootPath,token)).Count!=0)
            throw new InvalidOperationException("The checkout must be clean and still at the reviewed HEAD. Commit or resolve local changes first; no checkout or reset is performed.");
    }
}

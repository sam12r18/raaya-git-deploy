using RaayaGitDeploy.Core.Git;
using RaayaGitDeploy.Infrastructure.GitCli;

namespace RaayaGitDeploy.Infrastructure.Tests.GitCli;
public sealed class EditorSelectedCommitTests
{
    [Fact]
    public async Task OnlyReviewedSelectedPathIsCommittedAndUnrelatedStageRemains()
    {
        await WithRepo(async (root,runner,git,service,context,ct)=>{
            File.WriteAllText(Path.Combine(root,"app[1].txt"),"edited selected\n");
            File.WriteAllText(Path.Combine(root,"app1.txt"),"edited wildcard neighbor\n");
            File.WriteAllText(Path.Combine(root,"other.txt"),"staged other\n");
            await Run(runner,root,ct,"add","other.txt");
            var review=await service.ReviewEditorCommitAsync(context,["app[1].txt"],ct);
            Assert.Contains("edited selected",Assert.Single(review.Files).Diff);
            Assert.DoesNotContain("edited wildcard neighbor",review.Files[0].Diff);
            var next=await service.CommitEditorSelectionAsync(review,"editor change",ct);
            Assert.NotEqual(context.HeadSha,next.HeadSha);
            Assert.Equal(context.BranchName,next.BranchName);
            Assert.Equal("app[1].txt",(await Run(runner,root,ct,"diff-tree","--no-commit-id","--name-only","-r",next.HeadSha)).Trim());
            Assert.Equal("other.txt",(await Run(runner,root,ct,"diff","--cached","--name-only")).Trim());
            Assert.Contains("app1.txt",await Run(runner,root,ct,"diff","--name-only"));
            Assert.Equal("edited selected",(await Run(runner,root,ct,"show","HEAD:app[1].txt")).Trim());
        });
    }

    [Fact]
    public async Task StaleBytesStagedSelectedUnsafePathAndOperationAreRefusedWithoutMutation()
    {
        await WithRepo(async (root,runner,git,service,context,ct)=>{
            File.WriteAllText(Path.Combine(root,"app[1].txt"),"first edit\n");
            var review=await service.ReviewEditorCommitAsync(context,["app[1].txt"],ct);
            File.WriteAllText(Path.Combine(root,"app[1].txt"),"second edit\n");
            await Assert.ThrowsAsync<InvalidOperationException>(()=>service.CommitEditorSelectionAsync(review,"stale",ct));
            Assert.Equal(context,await git.GetContextAsync(root,ct));
            await Assert.ThrowsAnyAsync<Exception>(()=>service.ReviewEditorCommitAsync(context,["../outside"],ct));
            await Run(runner,root,ct,"--literal-pathspecs","add","app[1].txt");
            await Assert.ThrowsAsync<InvalidOperationException>(()=>service.ReviewEditorCommitAsync(context,["app[1].txt"],ct));
            await Run(runner,root,ct,"--literal-pathspecs","restore","--staged","--","app[1].txt");
            await service.VerifyEditorOperationContextAsync(context,ct);
            File.WriteAllText(Path.Combine(root,".git","MERGE_HEAD"),context.HeadSha+"\n");
            await Assert.ThrowsAsync<InvalidOperationException>(()=>service.VerifyEditorOperationContextAsync(context,ct));
            await Assert.ThrowsAsync<InvalidOperationException>(()=>service.ReviewEditorCommitAsync(context,["app[1].txt"],ct));
            File.Delete(Path.Combine(root,".git","MERGE_HEAD"));
            await Run(runner,root,ct,"switch","-c","another");
            await Assert.ThrowsAsync<InvalidOperationException>(()=>service.ReviewEditorCommitAsync(context,["app[1].txt"],ct));
            Assert.Equal(context.HeadSha,(await git.GetContextAsync(root,ct)).HeadSha);
        });
    }

    [Fact]
    public async Task HookChangesDoNotSilentlyAuthorizeNewWorkspaceHeadOrUpload()
    {
        await WithRepo(async (root,runner,git,service,context,ct)=>{
            File.WriteAllText(Path.Combine(root,"app[1].txt"),"reviewed text\n");
            var review=await service.ReviewEditorCommitAsync(context,["app[1].txt"],ct);
            var hook=Path.Combine(root,".git","hooks","pre-commit");
            File.WriteAllText(hook,"#!/bin/sh\nprintf 'hook changed file\\n' > 'app[1].txt'\n");
            if(!OperatingSystem.IsWindows())File.SetUnixFileMode(hook,UnixFileMode.UserRead|UnixFileMode.UserWrite|UnixFileMode.UserExecute);
            // A real normal Git hook may change the checkout. The existing Git commit
            // may already exist, but the verified workspace rebind must be refused.
            await Assert.ThrowsAsync<InvalidOperationException>(()=>service.CommitEditorSelectionAsync(review,"reviewed",ct));
            Assert.Contains("hook changed file",File.ReadAllText(Path.Combine(root,"app[1].txt")));
            Assert.NotEqual(context.HeadSha,(await git.GetContextAsync(root,ct)).HeadSha);
        });
    }

    private static async Task WithRepo(Func<string,GitProcessRunner,GitRepositoryService,GitMutationService,GitRepositoryContext,CancellationToken,Task> test)
    {
        var ct=TestContext.Current.CancellationToken;
        var root=Path.Combine(Path.GetTempPath(),"rgd-editor-"+Guid.NewGuid().ToString("N"));Directory.CreateDirectory(root);
        try{
            var runner=new GitProcessRunner();var service=new GitMutationService(runner);var git=new GitRepositoryService(runner);
            await Run(runner,root,ct,"init","-b","main");
            await Run(runner,root,ct,"config","user.email","sample@example.invalid");
            await Run(runner,root,ct,"config","user.name","Sample");
            foreach(var file in new[]{"app[1].txt","app1.txt","other.txt"})File.WriteAllText(Path.Combine(root,file),"original\n");
            await Run(runner,root,ct,"add","--",".");await Run(runner,root,ct,"commit","-m","initial");
            await test(root,runner,git,service,await git.GetContextAsync(root,ct),ct);
        }finally{if(Directory.Exists(root)){foreach(var f in Directory.EnumerateFiles(root,"*",SearchOption.AllDirectories))File.SetAttributes(f,File.GetAttributes(f)&~FileAttributes.ReadOnly);Directory.Delete(root,true);}}
    }
    private static async Task<string> Run(GitProcessRunner runner,string root,CancellationToken token,params string[] args)
    {var result=await runner.RunAsync(root,args,token);Assert.Equal(0,result.ExitCode);return result.StandardOutput;}
}

using RaayaGitDeploy.Core.Deployment;
using RaayaGitDeploy.Core.Git;
using RaayaGitDeploy.Presentation.Deployment;

namespace RaayaGitDeploy.Presentation.Tests.Deployment;

public sealed class DeploymentQueueViewModelTests
{
    [Fact]
    public void AddGitSelection_NormalizesDuplicates_WithoutMutatingReviewSelection()
    {
        var viewModel = new DeploymentQueueViewModel();
        var reviewSelection = new[] { "src/App.cs", "README.md" };

        viewModel.AddGitSelection("src/App.cs");
        viewModel.AddGitSelection(@"src\.\App.cs");

        var item = Assert.Single(viewModel.Items);
        Assert.Equal("src/App.cs", item.LocalPath.Replace('\\', '/'));
        Assert.Equal(DeploymentQueueSource.GitSelection, item.Source);
        Assert.Equal(reviewSelection, new[] { "src/App.cs", "README.md" });
    }

    [Fact]
    public void ManualItems_RecordSource_AndSupportRemoveAndClear()
    {
        var viewModel = new DeploymentQueueViewModel();

        viewModel.AddFile("assets/app.js");
        viewModel.AddFolder("assets/css");

        Assert.Collection(
            viewModel.Items,
            item => Assert.Equal(DeploymentQueueSource.ManualFile, item.Source),
            item => Assert.Equal(DeploymentQueueSource.ManualFolder, item.Source));

        viewModel.Remove(viewModel.Items[0]);
        Assert.Single(viewModel.Items);

        viewModel.Clear();
        Assert.Empty(viewModel.Items);
    }

    [Fact]
    public void GitSelection_preserves_delete_and_rename_operations()
    {
        var queue = new DeploymentQueueViewModel();
        var root = Path.GetFullPath(Path.Combine(Path.GetTempPath(), "rgd-repo"));
        queue.AddGitChanges(root, [
            new GitChange("deleted.txt", GitChangeKind.Deleted),
            new GitChange("new.txt", GitChangeKind.Renamed, "old.txt")
        ]);
        var plan = new DeploymentPlanner().Plan(root, "/public_html", queue.Items, dryRun: true);
        Assert.Collection(plan.Operations,
            op => { Assert.Equal(DeploymentOperationKind.Delete, op.Kind); Assert.Equal("/public_html/deleted.txt", op.RemotePath); },
            op => { Assert.Equal(DeploymentOperationKind.Delete, op.Kind); Assert.Equal("/public_html/old.txt", op.RemotePath); },
            op => { Assert.Equal(DeploymentOperationKind.Upload, op.Kind); Assert.Equal("/public_html/new.txt", op.RemotePath); });
    }

    [Fact]
    public void Invalid_git_selection_does_not_partially_change_queue()
    {
        var queue = new DeploymentQueueViewModel();
        var root = Path.GetTempPath();
        Assert.Throws<InvalidOperationException>(() => queue.AddGitChanges(root, [
            new GitChange("good.txt", GitChangeKind.Added),
            new GitChange("conflict.txt", GitChangeKind.Conflicted)
        ]));
        Assert.Empty(queue.Items);
    }

    [Fact]
    public void QueueItem_LeavesRemoteMappingForLaterPlanning()
    {
        var viewModel = new DeploymentQueueViewModel();

        viewModel.AddGitSelection("src/App.cs");

        Assert.Null(Assert.Single(viewModel.Items).RemotePath);
    }
    [Fact]
    public void Generated_output_expands_files_and_deduplicates_without_losing_hidden_web_config()
    {
        var root = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(Path.Combine(root, "public", "build"));
        try
        {
            File.WriteAllText(Path.Combine(root,"public","build","app.js"), "bundle");
            File.WriteAllText(Path.Combine(root,"public","build",".htaccess"), "config");
            var queue = new DeploymentQueueViewModel();
            Assert.Equal(2,queue.AddRepositoryPath(root,"public/build",true));
            Assert.All(queue.Items, x=>Assert.Equal(DeploymentQueueSource.GeneratedRule,x.Source));
            var version=queue.Version;
            Assert.Equal(0,queue.AddRepositoryPath(root,"public/build/app.js",false));
            Assert.Equal(version,queue.Version);
            var plan=new DeploymentPlanner().Plan(root,"/public_html",queue.Items,true);
            Assert.Contains(plan.Operations,x=>x.RemotePath=="/public_html/public/build/.htaccess");
        }
        finally { Directory.Delete(root,true); }
    }

    [Fact]
    public void Private_or_traversing_path_and_conflicting_delete_never_partially_mutate_queue()
    {
        var root=Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(Path.Combine(root,"dist"));
        try
        {
            File.WriteAllText(Path.Combine(root,"dist","app.js"),"bundle");
            File.WriteAllText(Path.Combine(root,"dist",".env"),"fixture");
            var queue=new DeploymentQueueViewModel();
            Assert.Throws<InvalidOperationException>(()=>queue.AddRepositoryPath(root,"../outside",true));
            Assert.Throws<InvalidOperationException>(()=>queue.AddRepositoryPath(root,"dist",true));
            Assert.Empty(queue.Items);
            queue.AddGitChanges(root,[new GitChange("dist/app.js",GitChangeKind.Deleted)]);
            Assert.Throws<InvalidOperationException>(()=>queue.AddRepositoryPath(root,"dist/app.js",true));
            Assert.Equal(DeploymentQueueAction.Delete,Assert.Single(queue.Items).Action);
        }
        finally { Directory.Delete(root,true); }
    }
}

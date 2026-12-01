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
}

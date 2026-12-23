using RaayaGitDeploy.Core.Deployment;

namespace RaayaGitDeploy.Core.Tests.Deployment;

public sealed class DeploymentPlannerTests
{
    [Fact]
    public void Plan_MapsRepositoryFileUnderRemoteRoot()
    {
        var planner = new DeploymentPlanner();
        var repositoryRoot = Path.GetFullPath(Path.Combine(Path.GetTempPath(), "repo"));
        var localPath = Path.Combine(repositoryRoot, "src", "App.cs");

        var plan = planner.Plan(repositoryRoot, "/var/www/app", [localPath]);

        var operation = Assert.Single(plan.Operations);
        Assert.Equal(DeploymentOperationKind.Upload, operation.Kind);
        Assert.Equal(localPath, operation.LocalPath);
        Assert.Equal("/var/www/app/src/App.cs", operation.RemotePath);
    }

    [Fact]
    public void Plan_RejectsLocalPathOutsideRepositoryRoot()
    {
        var planner = new DeploymentPlanner();
        var repositoryRoot = Path.GetFullPath(Path.Combine(Path.GetTempPath(), "repo"));
        var outsidePath = Path.GetFullPath(Path.Combine(repositoryRoot, "..", "secrets.txt"));

        Assert.Throws<InvalidOperationException>(() =>
            planner.Plan(repositoryRoot, "/var/www/app", [outsidePath]));
    }

    [Fact]
    public void Plan_RejectsRemoteRootTraversal()
    {
        var planner = new DeploymentPlanner();
        var repositoryRoot = Path.GetFullPath(Path.Combine(Path.GetTempPath(), "repo"));
        var localPath = Path.Combine(repositoryRoot, "src", "App.cs");

        Assert.Throws<ArgumentException>(() =>
            planner.Plan(repositoryRoot, "/var/www/../etc", [localPath]));
    }

    [Fact]
    public void DryRun_DoesNotInvokeRemoteMutation()
    {
        var planner = new DeploymentPlanner();
        var repositoryRoot = Path.GetFullPath(Path.Combine(Path.GetTempPath(), "repo"));
        var localPath = Path.Combine(repositoryRoot, "assets", "site.css");

        var plan = planner.Plan(repositoryRoot, "/srv/site", [localPath], dryRun: true);

        Assert.True(plan.IsDryRun);
        Assert.All(plan.Operations, operation => Assert.Equal(DeploymentOperationKind.Upload, operation.Kind));
    }

    [Fact]
    public void Queue_plan_maps_delete_without_requiring_local_file()
    {
        var planner = new DeploymentPlanner();
        var repositoryRoot = Path.GetFullPath(Path.Combine(Path.GetTempPath(), $"repo-{Guid.NewGuid():N}"));
        var deletedPath = Path.Combine(repositoryRoot, "gone.php");
        var item = new DeploymentQueueItem(
            deletedPath,
            DeploymentQueueSource.GitDetected,
            Action: DeploymentQueueAction.Delete);

        var plan = planner.Plan(repositoryRoot, "/public_html", [item]);

        var operation = Assert.Single(plan.Operations);
        Assert.Equal(DeploymentOperationKind.Delete, operation.Kind);
        Assert.Equal(deletedPath, operation.LocalPath);
        Assert.Equal("/public_html/gone.php", operation.RemotePath);
    }

    [Fact]
    public void Queue_plan_rejects_delete_path_outside_repository()
    {
        var planner = new DeploymentPlanner();
        var repositoryRoot = Path.GetFullPath(Path.Combine(Path.GetTempPath(), $"repo-{Guid.NewGuid():N}"));
        var outsidePath = Path.GetFullPath(Path.Combine(repositoryRoot, "..", "outside.php"));
        var item = new DeploymentQueueItem(
            outsidePath,
            DeploymentQueueSource.GitDetected,
            Action: DeploymentQueueAction.Delete);

        Assert.Throws<InvalidOperationException>(() =>
            planner.Plan(repositoryRoot, "/public_html", [item]));
    }
    private static ServerProfile Mapped(params DeploymentPathMapping[] rules) =>
        ServerProfilePolicy.Create("hub","RaayaHub","example.test",21,"user","/","credential:hub",ServerTransportKind.Ftps,rules);

    [Fact]
    public void Laravel_mapping_strips_public_prefix_and_keeps_core_paths_for_one_connection()
    {
        var repo=Path.Combine(Path.GetTempPath(),"raayacore");
        var profile=Mapped(new(".", "/raaya_core"), new("public", "/public_html"));
        var queue=new DeploymentQueueItem[] {
            new("app/Models/App.php",DeploymentQueueSource.GitDetected),
            new("routes/web.php",DeploymentQueueSource.GitDetected),
            new("public/build/app.js",DeploymentQueueSource.GeneratedRule),
            new("public/images/old.png",DeploymentQueueSource.GitDetected,Action:DeploymentQueueAction.Delete)
        };
        var plan=new DeploymentPlanner().Plan(repo,profile,queue,true);
        Assert.Equal(new[]{"/raaya_core/app/Models/App.php","/raaya_core/routes/web.php","/public_html/build/app.js","/public_html/images/old.png"},plan.Operations.Select(x=>x.RemotePath));
        Assert.Equal(DeploymentOperationKind.Delete,plan.Operations[^1].Kind);
    }

    [Fact]
    public void Longest_mapping_wins_and_unmapped_files_cannot_fall_through_to_ftp_root()
    {
        var repo=Path.Combine(Path.GetTempPath(),"raayacore");
        var profile=Mapped(new("public","/public_html"),new("public/build","/static-assets"));
        var planner=new DeploymentPlanner();
        Assert.Equal("/static-assets/app.js",Assert.Single(planner.Plan(repo,profile,[new("public/build/app.js",DeploymentQueueSource.GeneratedRule)],true).Operations).RemotePath);
        var ignored = Assert.Single(planner.Plan(repo,profile,[new("app/secret.php",DeploymentQueueSource.GitDetected)],true).Operations);
        Assert.Equal(DeploymentOperationKind.Skip, ignored.Kind);
        Assert.Equal(string.Empty, ignored.RemotePath);
        Assert.Equal("No destination folder mapping for: app/secret.php", ignored.SkipReason);
    }

    [Fact]
    public void Mapping_rejects_remote_root_escape_duplicate_destination_and_invalid_paths()
    {
        var repo=Path.Combine(Path.GetTempPath(),"raayacore");
        Assert.Throws<ArgumentException>(()=>DeploymentPathMappings.Parse("public => /other","/account"));
        Assert.Throws<ArgumentException>(()=>DeploymentPathMappings.Parse("public => /account/../other","/account"));
        var planner=new DeploymentPlanner();
        var profile=Mapped(new("one","/public_html"),new("two","/public_html"));
        Assert.Throws<InvalidOperationException>(()=>planner.Plan(repo,profile,[new("one/app.js",DeploymentQueueSource.GitDetected),new("unmapped/docs.md",DeploymentQueueSource.GitDetected),new("two/app.js",DeploymentQueueSource.GitDetected)],true));
        Assert.Throws<InvalidOperationException>(()=>planner.Plan(repo,profile,[new("unmapped/docs.md",DeploymentQueueSource.GitDetected,"/public_html/docs.md")],true));
        Assert.Throws<InvalidOperationException>(()=>planner.Plan(repo,profile,[new("../outside.md",DeploymentQueueSource.GitDetected)],true));
    }

    [Fact]
    public void Mapped_protected_paths_are_reviewable_skips_and_never_receive_a_destination()
    {
        var repo=Path.Combine(Path.GetTempPath(),"raayacore");
        var profile=Mapped(new(".", "/raaya_core"), new("public", "/public_html"));
        var planner=new DeploymentPlanner();
        var paths=new[] {"app/Service.php",".env.example",".env","config/.ENV.production","nested/.git/config","public/app.js"};
        var items=paths.Select(path=>new DeploymentQueueItem(path,DeploymentQueueSource.GitDetected)).ToArray();
        var plan=planner.Plan(repo,profile,items,true);
        Assert.Equal(2,plan.Operations.Count(x=>x.Kind==DeploymentOperationKind.Upload));
        Assert.Equal(new[]{"/raaya_core/app/Service.php","/public_html/app.js"},plan.Operations.Where(x=>x.Kind==DeploymentOperationKind.Upload).Select(x=>x.RemotePath));
        var skipped=plan.Operations.Where(x=>x.Kind==DeploymentOperationKind.Skip).ToArray();
        Assert.Equal(4,skipped.Length);
        Assert.All(skipped, operation=>{
            Assert.Empty(operation.RemotePath);
            Assert.Contains("Protected local path",operation.SkipReason!);
        });
        Assert.Contains(skipped, x=>x.SkipReason!.Contains(".env.example"));
        Assert.Equal(plan.Operations,planner.Plan(repo,profile,items,false).Operations);
        Assert.Throws<InvalidOperationException>(()=>DeploymentPathMappings.TryResolve(profile.PathMappings!, ".env"));
        var deletion=Assert.Single(planner.Plan(repo,profile,[new(".env",DeploymentQueueSource.GitDetected,Action:DeploymentQueueAction.Delete)],true).Operations);
        Assert.Equal(DeploymentOperationKind.Skip,deletion.Kind);
        Assert.Empty(deletion.RemotePath);
    }
}

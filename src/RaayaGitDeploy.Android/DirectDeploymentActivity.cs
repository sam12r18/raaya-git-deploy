using global::Android.App;
using global::Android.OS;

namespace RaayaGitDeploy.Android;

[Activity(Label = "صف انتقال رایا", Exported = false,
    ConfigurationChanges = global::Android.Content.PM.ConfigChanges.Orientation | global::Android.Content.PM.ConfigChanges.ScreenSize)]
public sealed class DirectDeploymentActivity : Activity
{
    protected override void OnCreate(Bundle? state)
    {
        base.OnCreate(state);
        // Legacy review intents contain no project ID or confirmed per-project destination.
        // Never allow a raw shared connection to bypass the project-specific target.
        StartActivity(new global::Android.Content.Intent(this,typeof(DirectProjectsActivity)));
        Finish();
    }
}

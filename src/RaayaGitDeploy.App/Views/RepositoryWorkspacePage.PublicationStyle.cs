using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using RaayaGitDeploy.Infrastructure.GitCli;

namespace RaayaGitDeploy.App.Views;

public sealed partial class RepositoryWorkspacePage
{
    // Use styles with ThemeResource brushes, so a live theme change does not
    // require recalculating the host state or doing another network request.
    private void ApplyPublicationBadgeStyle(Button button, CommitPublicationState state)
    {
        var key = state switch
        {
            CommitPublicationState.Published => "CommitBadgePublishedStyle",
            CommitPublicationState.Partial => "CommitBadgePartialStyle",
            CommitPublicationState.NotPublished => "CommitBadgeNotPublishedStyle",
            _ => "CommitBadgeUnknownStyle"
        };

        // ListView containers are recycled; always reset both known and unknown states.
        button.Style = (Style)Resources[key];
    }
}

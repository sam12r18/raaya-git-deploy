using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using RaayaGitDeploy.Presentation.Deployment;

namespace RaayaGitDeploy.App.Views;

internal static class DeploymentConfirmationDialogFactory
{
    public static ContentDialog Create(XamlRoot xamlRoot, DeploymentReviewSnapshot review, bool plainFtp = false, IReadOnlyList<string>? sensitivePaths = null)
    {
        ArgumentNullException.ThrowIfNull(xamlRoot);
        ArgumentNullException.ThrowIfNull(review);

        var confirmation = DeploymentReviewConfirmation.From(review);
        var detail = new TextBlock
        {
            Text = confirmation.Detail,
            TextWrapping = TextWrapping.Wrap,
            IsTextSelectionEnabled = true,
            FontFamily = new FontFamily("Consolas")
        };

        var content = new StackPanel { Spacing = 10 };
        if (plainFtp)
            content.Children.Add(new InfoBar { IsOpen = true, IsClosable = false, Severity = InfoBarSeverity.Warning,
                Title = "Unencrypted FTP", Message = "This server uses plain FTP. Password and deployment data are not encrypted in transit. Prefer FTPS." });
        if (confirmation.IsDestructive)
        {
            content.Children.Add(new InfoBar
            {
                IsOpen = true,
                IsClosable = false,
                Severity = InfoBarSeverity.Warning,
                Title = "Remote deletion is part of this reviewed plan",
                Message = "Only continue if the target profile, remote root, and destructive paths below are correct."
            });
        }
        CheckBox? sensitiveConfirmation = null;
        if (sensitivePaths is { Count: > 0 })
        {
            content.Children.Add(new InfoBar { IsOpen = true, IsClosable = false, Severity = InfoBarSeverity.Warning,
                Title = "Sensitive files selected", Message = string.Join(", ", sensitivePaths) + "\nCheck the mapped paths; public destinations may expose secrets." });
            sensitiveConfirmation = new CheckBox { Content = "I explicitly authorize uploading these sensitive files." };
            content.Children.Add(sensitiveConfirmation);
        }
        content.Children.Add(detail);

        var dialog = new ContentDialog
        {
            XamlRoot = xamlRoot,
            Title = confirmation.Title,
            Content = new ScrollViewer
            {
                MaxHeight = 460,
                HorizontalScrollBarVisibility = ScrollBarVisibility.Auto,
                VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
                Content = content
            },
            PrimaryButtonText = confirmation.PrimaryActionText,
            CloseButtonText = "Cancel",
            DefaultButton = ContentDialogButton.Close,
            IsPrimaryButtonEnabled = sensitiveConfirmation is null
        };
        if (sensitiveConfirmation is not null)
        {
            sensitiveConfirmation.Checked += (_, _) => dialog.IsPrimaryButtonEnabled = true;
            sensitiveConfirmation.Unchecked += (_, _) => dialog.IsPrimaryButtonEnabled = false;
        }
        return dialog;
    }
}

using System.Text.Json;
using System.Diagnostics;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.Web.WebView2.Core;
using RaayaGitDeploy.Presentation.Terminal;
using Windows.ApplicationModel.DataTransfer;

namespace RaayaGitDeploy.App.Views;

public sealed partial class RepositoryWorkspacePage
{
    private const string TerminalOrigin = "https://rd-terminal.local";
    private const string TerminalPage = TerminalOrigin + "/index.html";
    private const int MaxTerminalInputCharacters = 128 * 1024;
    private readonly SemaphoreSlim _terminalInputGate = new(1, 1);
    private TaskCompletionSource<bool>? _terminalRendererReady;
    private long _promptCheckSerial;
    private long _terminalSelectionEpoch;
    private int? _lastSelectedTerminalId;
    private (int TabId, long Request, long Revision, TaskCompletionSource<bool> Completion)? _promptCheck;
    private bool _terminalRendererConfigured;
    private bool _terminalOperationBusy;
    private bool _terminalRendererIsReady;
    private bool _terminalClosing;
    private string? _terminalFailure;
    private Task? _terminalDisposal;
    private TerminalTabWorkspace? _terminalTabs;
    private TerminalTabWorkspace TerminalTabs => _terminalTabs ??= new(_terminal.CreateSibling);
    private readonly Dictionary<int, bool> _terminalLastRunning = [];
    private readonly Dictionary<int, string> _terminalErrors = [];
    private readonly Dictionary<int, (int Columns, int Rows)> _terminalSizes = [];

    private async Task EnsureTerminalRendererAsync()
    {
        if (_terminalRendererIsReady) return;
        if (_terminalRendererReady is { Task: { IsCompleted: false } } existing)
        {
            await existing.Task.WaitAsync(TimeSpan.FromSeconds(15));
            return;
        }

        var ready = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        _terminalRendererReady = ready;
        try
        {
            await TerminalWebView.EnsureCoreWebView2Async();
            var core = TerminalWebView.CoreWebView2 ?? throw new InvalidOperationException("The terminal renderer is unavailable. Install Microsoft Edge WebView2 Runtime.");
            if (!_terminalRendererConfigured)
            {
                var assetFolder = Path.Combine(AppContext.BaseDirectory, "Assets", "Terminal");
                if (!File.Exists(Path.Combine(assetFolder, "index.html")))
                    throw new InvalidOperationException("The terminal renderer assets are missing. Rebuild the desktop application.");

                core.SetVirtualHostNameToFolderMapping("rd-terminal.local", assetFolder, CoreWebView2HostResourceAccessKind.Deny);
                core.Settings.IsWebMessageEnabled = true;
                core.Settings.AreHostObjectsAllowed = false;
                core.Settings.AreDevToolsEnabled = false;
                core.Settings.AreDefaultContextMenusEnabled = false;

                // Only the bundled renderer may communicate with the PowerShell process. VT output
                // is treated as data, and this WebView never navigates to external content.
                core.NavigationStarting += (_, args) =>
                {
                    args.Cancel = !string.Equals(args.Uri, TerminalPage, StringComparison.Ordinal);
                    if (args.Cancel) return;
                    _terminalRendererIsReady = false;
                    _promptCheck?.Completion.TrySetResult(false);
                    foreach (var existing in TerminalTabs.Tabs) existing.Terminal.InvalidateRenderedPrompt();
                };
                core.NewWindowRequested += (_, args) => args.Handled = true;
                core.PermissionRequested += (_, args) => args.State = CoreWebView2PermissionState.Deny;
                // The bundled page's CSP disallows all network connections and permits
                // scripts/styles only from its own mapped local origin.
                core.NavigationCompleted += (_, args) =>
                {
                    if (!args.IsSuccess)
                        _terminalRendererReady?.TrySetException(new InvalidOperationException("The bundled terminal renderer failed to load."));
                };
                core.WebMessageReceived += TerminalWebMessageReceived;
                _terminalRendererConfigured = true;
            }

            core.Navigate(TerminalPage);
            await ready.Task.WaitAsync(TimeSpan.FromSeconds(15));
        }
        catch
        {
            _terminalRendererIsReady = false;
            _terminalRendererReady = null;
            throw;
        }
    }

    private async Task OpenTerminalSectionAsync()
    {
        await LoadTerminalShortcutListAsync();
        if(_testOutputVisible){ShowTestConsole();return;}
        RefreshTerminalSurface();
        if (TerminalTabs.Selected is not null)
        {
            SelectTerminalTab(TerminalTabs.Selected.Id);
            return;
        }
        if (!string.IsNullOrWhiteSpace(ViewModel.RepositoryPath)) await StartTerminalAsync();
    }

    private async void TerminalStart_Click(object sender, RoutedEventArgs e) { if(_testRunCancellation is not null)return; if(_testOutputVisible){_testOutputVisible=false;TestConsolePane.Visibility=Visibility.Collapsed;TerminalShellPane.Visibility=Visibility.Visible;} await StartTerminalAsync(); }

    private async Task StartTerminalAsync()
    {
        if (_terminalOperationBusy || _terminalClosing) return;
        _terminalOperationBusy = true;
        await _terminalInputGate.WaitAsync();
        TerminalTab? tab = null;
        try
        {
            var repository = ViewModel.RepositoryPath;
            if (string.IsNullOrWhiteSpace(repository))
                throw new InvalidOperationException("Open a repository before starting the terminal.");
            _terminalFailure = null;
            var rendererWasReady = _terminalRendererIsReady;
            try { await EnsureTerminalRendererAsync(); }
            catch (Exception ex)
            {
                _terminalFailure = ExplainTerminalRendererFailure(ex);
                ShowError(_terminalFailure);
                return;
            }

            // Recreate renderer panes only if the WebView itself had to be recreated; normal tab
            // selection never destroys an xterm or its scrollback.
            if (!rendererWasReady)
                foreach (var existing in TerminalTabs.Tabs)
                    PostTerminal(new { type = "session", generation = existing.Id, running = existing.Terminal.IsRunning, reset = false });

            if (_terminalClosing || !string.Equals(repository, ViewModel.RepositoryPath, StringComparison.OrdinalIgnoreCase)) return;
            tab = TerminalTabs.Add(repository);
            PostTerminal(new { type = "session", generation = tab.Id, running = false, reset = false });
            SelectTerminalTab(tab.Id);
            await tab.Terminal.StartAsync(CancellationToken.None);
            _terminalLastRunning[tab.Id] = tab.Terminal.IsRunning;
            PostTerminal(new { type = "session", generation = tab.Id, running = tab.Terminal.IsRunning, reset = false, focus = true });
        }
        catch (Exception ex)
        {
            var error = $"PowerShell/ConPTY could not start (0x{ex.HResult:X8}): {ex.Message}";
            if (tab is not null) _terminalErrors[tab.Id] = error;
            else _terminalFailure = error;
            ShowError(error);
        }
        finally
        {
            _terminalOperationBusy = false;
            _terminalInputGate.Release();
            RefreshTerminalTabStrip();
            RefreshTerminalSurface();
        }
    }

    private void SelectTerminalTab(int id)
    {
        if (!TerminalTabs.Select(id)) return;
        if (_lastSelectedTerminalId != id)
        {
            _lastSelectedTerminalId = id;
            _terminalSelectionEpoch++;
        }
        PostTerminal(new { type = "select", generation = id });
        RefreshTerminalTabStrip();
        RefreshTerminalSurface();
        TerminalWebView.Focus(FocusState.Programmatic);
    }

    private void RefreshTerminalTabStrip()
    {
        TerminalTabStrip.Children.Clear();
        foreach (var tab in TerminalTabs.Tabs)
        {
            var selected = TerminalTabs.Selected == tab;
            var chrome = new Border { Style = (Style)Resources[selected ? "TerminalTabChromeSelected" : "TerminalTabChrome"], Padding = new Thickness(1, 0, 3, 0) };
            var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 0 };
            var transparent = new Microsoft.UI.Xaml.Media.SolidColorBrush(Microsoft.UI.Colors.Transparent);
            var select = new Button { Content = new TextBlock { Text = tab.Label, FontWeight = selected ? Microsoft.UI.Text.FontWeights.SemiBold : Microsoft.UI.Text.FontWeights.Normal },
                Background = transparent, BorderThickness = new Thickness(0), MinHeight = 28, Padding = new Thickness(8, 3, 4, 3) };
            ToolTipService.SetToolTip(select, tab.RepositoryPath);
            Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(select, selected ? tab.Label + " (selected)" : tab.Label);
            select.Click += (_, _) => { if (!_terminalOperationBusy) SelectTerminalTab(tab.Id); };
            var close = new Button { Content = new FontIcon { Glyph = "\uE711", FontSize = 10 },
                Background = transparent, BorderThickness = new Thickness(0), MinWidth = 22, MinHeight = 22, Padding = new Thickness(2), VerticalAlignment = VerticalAlignment.Center };
            ToolTipService.SetToolTip(close, $"Close {tab.Label}");
            Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(close, $"Close {tab.Label}");
            close.Click += async (_, _) => await CloseTerminalTabAsync(tab.Id);
            row.Children.Add(select);
            row.Children.Add(close);
            chrome.Child = row;
            TerminalTabStrip.Children.Add(chrome);
        }
    }

    private async Task CloseTerminalTabAsync(int id)
    {
        if (_terminalOperationBusy || _terminalClosing || TerminalTabs.Find(id) is not { } tab) return;
        _terminalOperationBusy = true;
        try
        {
            if (tab.Terminal.IsRunning)
            {
                var confirm = new ContentDialog
                {
                    XamlRoot = XamlRoot, Title = "Close running terminal?",
                    Content = $"This stops only {tab.Label}; other terminals keep running.",
                    PrimaryButtonText = "Close terminal", CloseButtonText = "Cancel",
                    DefaultButton = ContentDialogButton.Close
                };
                if (await confirm.ShowAsync() != ContentDialogResult.Primary) return;
            }
            if (_terminalClosing) return;
            await _terminalInputGate.WaitAsync();
            try { await TerminalTabs.CloseAsync(id); }
            finally { _terminalInputGate.Release(); }
            PostTerminal(new { type = "close", generation = id });
            _terminalSizes.Remove(id);
            _terminalErrors.Remove(id);
            _terminalLastRunning.Remove(id);
            if (TerminalTabs.Selected is { } current) SelectTerminalTab(current.Id);
        }
        catch (Exception ex) { ShowError(ex.Message); }
        finally
        {
            _terminalOperationBusy = false;
            RefreshTerminalTabStrip();
            RefreshTerminalSurface();
        }
    }

    private static string ExplainTerminalRendererFailure(Exception error)
    {
        if (error.HResult == unchecked((int)0x8007007E) || error is DllNotFoundException)
            return "Embedded terminal: a WebView2 native dependency is missing (0x8007007E). Rebuild and run the complete x64 output folder, and install or repair Microsoft Edge WebView2 Runtime. External PowerShell is available.";
        if (error.HResult == unchecked((int)0x80070002) || error is FileNotFoundException)
            return $"Embedded terminal: WebView2 Runtime or renderer files were not found (0x{error.HResult:X8}). Install the Evergreen WebView2 Runtime or rebuild the complete x64 output folder. External PowerShell is available.";
        return $"Embedded terminal initialization failed (0x{error.HResult:X8}): {error.Message}. External PowerShell is available.";
    }

    private void TerminalExternal_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            var repository = TerminalTabs.Selected?.RepositoryPath ?? ViewModel.RepositoryPath;
            if (string.IsNullOrWhiteSpace(repository) || !Directory.Exists(repository))
                throw new InvalidOperationException("Open a valid repository before opening PowerShell.");
            var powershell = Path.Combine(Environment.SystemDirectory, "WindowsPowerShell", "v1.0", "powershell.exe");
            using var process = Process.Start(new ProcessStartInfo
            {
                FileName = powershell,
                Arguments = "-NoLogo",
                WorkingDirectory = repository,
                UseShellExecute = true
            });
            if (process is null) throw new InvalidOperationException("Windows could not open PowerShell.");
        }
        catch (Exception ex) { ShowError($"External PowerShell could not open: {ex.Message}"); }
    }

    private async void TerminalStop_Click(object sender, RoutedEventArgs e)
    {
        if (_terminalOperationBusy || _terminalClosing || TerminalTabs.Selected is not { } tab) return;
        _terminalOperationBusy = true;
        await _terminalInputGate.WaitAsync();
        try { await tab.Terminal.StopAsync(CancellationToken.None); }
        catch (Exception ex) { ShowError(ex.Message); }
        finally
        {
            _terminalInputGate.Release();
            _terminalOperationBusy = false;
            RefreshTerminalSurface();
        }
    }

    public Task DisposeTerminalWorkspaceAsync() => _terminalDisposal ??= DisposeTerminalWorkspaceCoreAsync();

    private async Task DisposeTerminalWorkspaceCoreAsync()
    {
        _terminalClosing = true;
        _terminalRefreshTimer.Stop();
        // Request termination before waiting for a potentially blocked shell input write.
        // Killing the child tree closes its stdin pipe and lets pending writes finish.
        if (_terminalTabs is not null)
        {
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
            try
            {
                var stopping = _terminalTabs.Tabs.Select(tab => tab.Terminal.StopAsync(timeout.Token)).ToArray();
                await Task.WhenAll(stopping).WaitAsync(timeout.Token);
            }
            catch (Exception ex) { Debug.WriteLine(ex); }
        }
        await _terminalInputGate.WaitAsync();
        try
        {
            if (_terminalTabs is not null) await _terminalTabs.DisposeAsync();
        }
        catch (Exception ex) { Debug.WriteLine(ex); }
        finally
        {
            try { await _terminal.DisposeAsync(); }
            finally { _terminalInputGate.Release(); }
        }
    }

    private async void TerminalWebMessageReceived(object? sender, CoreWebView2WebMessageReceivedEventArgs args)
    {
        if (!string.Equals(args.Source, TerminalPage, StringComparison.Ordinal)) return;
        try
        {
            using var document = JsonDocument.Parse(args.WebMessageAsJson);
            var message = document.RootElement;
            if (message.ValueKind != JsonValueKind.Object ||
                !message.TryGetProperty("type", out var typeValue) || typeValue.ValueKind != JsonValueKind.String) return;
            var type = typeValue.GetString();
            if (type == "ready")
            {
                if (_terminalClosing) return;
                // A new document has no prior emulator state. Recreate panes, but never
                // authorize from a pre-reload prompt or replay a lossy transcript.
                _promptCheck?.Completion.TrySetResult(false);
                _terminalRendererIsReady = true;
                foreach (var existing in TerminalTabs.Tabs)
                {
                    existing.Terminal.InvalidateRenderedPrompt();
                    PostTerminal(new { type = "session", generation = existing.Id, running = existing.Terminal.IsRunning, reset = true });
                }
                _terminalSizes.Clear();
                if (ViewModel.SelectedSection == RaayaGitDeploy.Presentation.Workspace.WorkspaceSection.Terminal && TerminalTabs.Selected is { } selected)
                    PostTerminal(new { type = "select", generation = selected.Id });
                _terminalRendererReady?.TrySetResult(true);
                RefreshTerminalSurface();
                return;
            }
            if (_terminalClosing) return;
            if (!message.TryGetProperty("generation", out var generationValue) ||
                !generationValue.TryGetInt32(out var id) || TerminalTabs.Find(id) is not { } tab) return;

            switch (type)
            {
                case "resize":
                    if (TerminalTabs.Selected == tab &&
                        message.TryGetProperty("cols", out var cols) && cols.TryGetInt32(out var columns) &&
                        message.TryGetProperty("rows", out var rows) && rows.TryGetInt32(out var lines) &&
                        columns is >= 2 and <= 1000 && lines is >= 2 and <= 500)
                        await ResizeTerminalAsync(tab, columns, lines);
                    break;
                case "prompt-snapshot":
                    if (message.TryGetProperty("revision", out var revisionValue) && revisionValue.TryGetInt64(out var revision) &&
                        message.TryGetProperty("line", out var lineValue) &&
                        lineValue.ValueKind is JsonValueKind.String or JsonValueKind.Null)
                    {
                        var recognized = tab.Terminal.ObserveRenderedPrompt(revision, lineValue.ValueKind == JsonValueKind.String ? lineValue.GetString() : null);
                        if (_promptCheck is { } check && check.TabId == id &&
                            message.TryGetProperty("request", out var requestValue) && requestValue.TryGetInt64(out var request) &&
                            request == check.Request)
                            check.Completion.TrySetResult(recognized && revision == check.Revision && TerminalTabs.Selected == tab &&
                                ViewModel.SelectedSection == RaayaGitDeploy.Presentation.Workspace.WorkspaceSection.Terminal);
                        if(TerminalTabs.Selected==tab) RefreshTerminalShortcutAvailability(tab);
                    }
                    break;
                case "input":
                    if (TryReadInputString(message, out var input))
                        await SendTerminalInputAsync(tab, input);
                    break;
                case "copy":
                    if (TerminalTabs.Selected == tab && TryReadInputString(message, out var selection) && selection.Length > 0)
                    {
                        var clipboard = new DataPackage();
                        clipboard.SetText(selection);
                        Clipboard.SetContent(clipboard);
                    }
                    break;
                case "paste":
                    if (TerminalTabs.Selected == tab) await PasteTerminalAsync(tab);
                    break;
            }
        }
        catch (Exception ex) when (ex is JsonException or InvalidOperationException or FormatException) { }
        catch (Exception ex) { ShowError(ex.Message); }
    }

    private async Task<long?> CheckVisibleTerminalPromptAsync(TerminalTab tab)
    {
        if (!_terminalRendererIsReady || _promptCheck is not null || TerminalTabs.Selected != tab ||
            ViewModel.SelectedSection != RaayaGitDeploy.Presentation.Workspace.WorkspaceSection.Terminal ||
            !CanSendTerminalInput(tab)) return null;
        var request = ++_promptCheckSerial;
        var revision = tab.Terminal.CurrentPromptCheckRevision;
        var completion = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        _promptCheck = (tab.Id, request, revision, completion);
        try
        {
            PostTerminal(new { type = "prompt-check", generation = tab.Id, request });
            return await completion.Task.WaitAsync(TimeSpan.FromSeconds(2)) ? revision : null;
        }
        catch (TimeoutException) { return null; }
        finally { _promptCheck = null; }
    }

    private static bool TryReadInputString(JsonElement message, out string text)
    {
        text = string.Empty;
        if (!message.TryGetProperty("data", out var value) || value.ValueKind != JsonValueKind.String) return false;
        text = value.GetString() ?? string.Empty;
        return text.Length <= MaxTerminalInputCharacters;
    }

    private bool CanSendTerminalInput(TerminalTab tab) =>
        !_terminalClosing && TerminalTabs.Find(tab.Id) == tab && tab.Terminal.IsRunning;

    private async Task SendTerminalInputAsync(TerminalTab tab, string input)
    {
        if (!CanSendTerminalInput(tab) || input.Length == 0) return;
        await _terminalInputGate.WaitAsync();
        try
        {
            if (CanSendTerminalInput(tab)) await tab.Terminal.SendAsync(input, CancellationToken.None);
        }
        finally { _terminalInputGate.Release(); }
    }

    private async Task ResizeTerminalAsync(TerminalTab tab, int columns, int rows)
    {
        if (!CanSendTerminalInput(tab)) return;
        await _terminalInputGate.WaitAsync();
        try
        {
            if (!CanSendTerminalInput(tab) || TerminalTabs.Selected != tab ||
                (_terminalSizes.TryGetValue(tab.Id, out var size) && size == (columns, rows))) return;
            await tab.Terminal.ResizeAsync(columns, rows, CancellationToken.None);
            _terminalSizes[tab.Id] = (columns, rows);
        }
        catch (InvalidOperationException) when (!tab.Terminal.IsRunning) { }
        finally { _terminalInputGate.Release(); }
    }

    private void TerminalCopy_Click(object sender, RoutedEventArgs e)
    {
        if (TerminalTabs.Selected is { } tab) PostTerminal(new { type = "copy", generation = tab.Id });
    }

    private async void TerminalPaste_Click(object sender, RoutedEventArgs e)
    {
        try { if (TerminalTabs.Selected is { } tab) await PasteTerminalAsync(tab); }
        catch (Exception ex) { ShowError(ex.Message); }
    }

    private async Task PasteTerminalAsync(TerminalTab tab)
    {
        if (!CanSendTerminalInput(tab) || TerminalTabs.Selected != tab) return;
        var clipboard = Clipboard.GetContent();
        if (!clipboard.Contains(StandardDataFormats.Text)) return;
        var data = await clipboard.GetTextAsync();
        if (!CanSendTerminalInput(tab) || TerminalTabs.Selected != tab) return;
        if (data.Length > MaxTerminalInputCharacters)
        {
            ShowError("Clipboard text is too large to paste safely into the terminal.");
            return;
        }
        PostTerminal(new { type = "paste", generation = tab.Id, data });
        PostTerminal(new { type = "focus", generation = tab.Id });
    }

    private void TerminalClear_Click(object sender, RoutedEventArgs e)
    {
        if (TerminalTabs.Selected is { } tab)
        {
            tab.Terminal.InvalidateRenderedPrompt();
            PostTerminal(new { type = "clear", generation = tab.Id });
            RefreshTerminalShortcutAvailability(tab);
        }
    }

    private void PostTerminal<T>(T message)
    {
        if (!_terminalRendererIsReady || TerminalWebView.CoreWebView2 is not { } core) return;
        try { core.PostWebMessageAsJson(JsonSerializer.Serialize(message)); }
        catch (Exception ex) when (ex is InvalidOperationException or System.Runtime.InteropServices.COMException)
        {
            _terminalRendererIsReady = false;
            _promptCheck?.Completion.TrySetResult(false);
            foreach (var tab in TerminalTabs.Tabs) tab.Terminal.InvalidateRenderedPrompt();
            _terminalFailure = "The terminal renderer stopped responding. Open a new session to recover.";
            ShowError(_terminalFailure);
        }
    }

    private void RefreshTerminalSurface()
    {
        if (TerminalState is null || _terminalClosing) return;
        var current = ViewModel.RepositoryPath;
        var selected = TerminalTabs.Selected;
        TerminalDirectory.Text = selected?.RepositoryPath ?? current ?? "Open a repository to start PowerShell";
        TerminalStartButton.IsEnabled = !string.IsNullOrWhiteSpace(current) && !_terminalOperationBusy && TerminalTabs.Tabs.Count < TerminalTabWorkspace.MaximumTabs;
        TerminalStopButton.IsEnabled = selected?.Terminal.IsRunning == true && !_terminalOperationBusy;
        TerminalExternalButton.IsEnabled = !string.IsNullOrWhiteSpace(selected?.RepositoryPath ?? current);
        RefreshTerminalShortcutAvailability(selected);
        var selectedError = selected is not null && _terminalErrors.TryGetValue(selected.Id, out var error) ? error : null;
        TerminalState.Text = _terminalOperationBusy ? "Starting / stopping…" :
            _terminalFailure ?? selectedError ?? (selected?.Terminal.IsRunning == true ? "Running · PowerShell" : selected?.Terminal.ExitCode is int code ? $"Exited ({code})" : "Stopped");

        if (!_terminalRendererIsReady) return;
        foreach (var tab in TerminalTabs.Tabs)
        {
            if (tab.Terminal.TryTakeRendererOutput(out var output, out var reset, out var revision))
            {
                if (reset) output = "[Terminal output backlog exceeded the limit.]\r\n" + output;
                PostTerminal(new { type = "output", generation = tab.Id, data = output, reset, revision });
            }
            if (!_terminalLastRunning.TryGetValue(tab.Id, out var wasRunning) || wasRunning != tab.Terminal.IsRunning)
            {
                _terminalLastRunning[tab.Id] = tab.Terminal.IsRunning;
                PostTerminal(new { type = "session", generation = tab.Id, running = tab.Terminal.IsRunning, reset = false });
            }
        }
    }
}

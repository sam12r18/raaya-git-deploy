using System.Text.Json;
using System.Diagnostics;
using Microsoft.UI.Xaml;
using Microsoft.Web.WebView2.Core;
using Windows.ApplicationModel.DataTransfer;

namespace RaayaGitDeploy.App.Views;

public sealed partial class RepositoryWorkspacePage
{
    private const string TerminalOrigin = "https://rd-terminal.local";
    private const string TerminalPage = TerminalOrigin + "/index.html";
    private const int MaxTerminalInputCharacters = 128 * 1024;
    private readonly SemaphoreSlim _terminalInputGate = new(1, 1);
    private TaskCompletionSource<bool>? _terminalRendererReady;
    private bool _terminalRendererConfigured;
    private bool _terminalOperationBusy;
    private bool _terminalRendererIsReady;
    private bool _terminalLastRunning;
    private string? _terminalFailure;
    private int _terminalGeneration;
    private (int Columns, int Rows)? _lastTerminalSize;
    private (int Columns, int Rows)? _requestedTerminalSize;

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
                core.NavigationStarting += (_, args) => args.Cancel = !string.Equals(args.Uri, TerminalPage, StringComparison.Ordinal);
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
        RefreshTerminalSurface();
        if (string.IsNullOrWhiteSpace(ViewModel.RepositoryPath)) return;
        if (_terminal.IsRunning && string.Equals(_terminalRepository, ViewModel.RepositoryPath, StringComparison.OrdinalIgnoreCase))
        {
            PostTerminal(new { type = "focus", generation = _terminalGeneration });
            return;
        }
        // Opening the terminal is an explicit user action, just like IDE terminal navigation.
        await StartTerminalAsync();
    }

    private async void TerminalStart_Click(object sender, RoutedEventArgs e)
    {
        if (_terminal.IsRunning && !_terminalOperationBusy)
        {
            var confirm = new Microsoft.UI.Xaml.Controls.ContentDialog
            {
                XamlRoot = XamlRoot,
                Title = "Restart PowerShell?",
                Content = "The running shell and its commands will stop.",
                PrimaryButtonText = "Restart",
                CloseButtonText = "Cancel",
                DefaultButton = Microsoft.UI.Xaml.Controls.ContentDialogButton.Close
            };
            if (await confirm.ShowAsync() != Microsoft.UI.Xaml.Controls.ContentDialogResult.Primary) return;
        }
        await StartTerminalAsync();
    }

    private async Task StartTerminalAsync()
    {
        if (_terminalOperationBusy) return;
        _terminalOperationBusy = true;
        try
        {
            var repository = ViewModel.RepositoryPath;
            if (string.IsNullOrWhiteSpace(repository))
                throw new InvalidOperationException("Open a repository before starting the terminal.");
            _terminalFailure = null;
            try { await EnsureTerminalRendererAsync(); }
            catch (Exception ex)
            {
                _terminalFailure = ExplainTerminalRendererFailure(ex);
                ShowError(_terminalFailure);
                return;
            }
            if (!string.Equals(repository, ViewModel.RepositoryPath, StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException("The selected repository changed. Open the terminal again.");

            _terminalGeneration++;
            PostTerminal(new { type = "session", generation = _terminalGeneration, running = false, reset = true });
            await _terminalInputGate.WaitAsync();
            try
            {
                if (!string.Equals(_terminalRepository, repository, StringComparison.OrdinalIgnoreCase))
                {
                    await _terminal.SwitchRepositoryAsync(repository, CancellationToken.None);
                    _terminalRepository = repository;
                }
                else if (_terminal.IsRunning)
                    await _terminal.StopAsync(CancellationToken.None);

                _terminal.ClearOutput();
                _lastTerminalSize = null;
                await _terminal.StartAsync(CancellationToken.None);
            }
            finally { _terminalInputGate.Release(); }

            _terminalLastRunning = _terminal.IsRunning;
            PostTerminal(new { type = "session", generation = _terminalGeneration, running = _terminal.IsRunning, reset = false, focus = true });
            if (_requestedTerminalSize is { } size)
                await ResizeTerminalAsync(size.Columns, size.Rows);
            TerminalWebView.Focus(FocusState.Programmatic);
        }
        catch (Exception ex)
        {
            _terminalFailure = $"PowerShell/ConPTY could not start (0x{ex.HResult:X8}): {ex.Message}";
            ShowError(_terminalFailure);
        }
        finally { _terminalOperationBusy = false; RefreshTerminalSurface(); }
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
            var repository = ViewModel.RepositoryPath;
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

    private async void TerminalStop_Click(object sender, RoutedEventArgs e) => await StopTerminalAsync();

    private async Task StopTerminalAsync()
    {
        if (_terminalOperationBusy) return;
        _terminalOperationBusy = true;
        try
        {
            _terminalGeneration++;
            PostTerminal(new { type = "session", generation = _terminalGeneration, running = false, reset = false });
            await _terminalInputGate.WaitAsync();
            try { await _terminal.StopAsync(CancellationToken.None); }
            finally { _terminalInputGate.Release(); }
        }
        catch (Exception ex) { ShowError(ex.Message); }
        finally { _terminalOperationBusy = false; RefreshTerminalSurface(); }
    }

    private async void TerminalWebMessageReceived(object? sender, CoreWebView2WebMessageReceivedEventArgs args)
    {
        if (!string.Equals(args.Source, TerminalPage, StringComparison.Ordinal)) return;
        try
        {
            using var document = JsonDocument.Parse(args.WebMessageAsJson);
            var message = document.RootElement;
            if (message.ValueKind != JsonValueKind.Object ||
                !message.TryGetProperty("type", out var typeValue) ||
                typeValue.ValueKind != JsonValueKind.String) return;

            var type = typeValue.GetString();
            if (type == "ready")
            {
                _terminalRendererIsReady = true;
                _terminalRendererReady?.TrySetResult(true);
                return;
            }

            if (!message.TryGetProperty("generation", out var generationValue) ||
                !generationValue.TryGetInt32(out var generation) ||
                generation != _terminalGeneration) return;

            switch (type)
            {
                case "resize":
                    if (message.TryGetProperty("cols", out var cols) && cols.TryGetInt32(out var columns) &&
                        message.TryGetProperty("rows", out var rows) && rows.TryGetInt32(out var lines) &&
                        columns is >= 2 and <= 1000 && lines is >= 2 and <= 500)
                    {
                        _requestedTerminalSize = (columns, lines);
                        await ResizeTerminalAsync(columns, lines);
                    }
                    break;
                case "input":
                    if (TryReadInputString(message, out var input))
                        await SendTerminalInputAsync(input, generation);
                    break;
                case "copy":
                    if (TryReadInputString(message, out var selection) && selection.Length > 0)
                    {
                        var clipboard = new DataPackage();
                        clipboard.SetText(selection);
                        Clipboard.SetContent(clipboard);
                    }
                    break;
                case "paste":
                    await PasteTerminalAsync(generation);
                    break;
            }
        }
        catch (Exception ex) when (ex is JsonException or InvalidOperationException or FormatException)
        {
            // Invalid or stale renderer messages must never reach the shell.
        }
        catch (Exception ex) { ShowError(ex.Message); }
    }

    private static bool TryReadInputString(JsonElement message, out string text)
    {
        text = string.Empty;
        if (!message.TryGetProperty("data", out var value) || value.ValueKind != JsonValueKind.String) return false;
        text = value.GetString() ?? string.Empty;
        return text.Length <= MaxTerminalInputCharacters;
    }

    private bool CanSendTerminalInput(int generation) =>
        generation == _terminalGeneration && !_terminalOperationBusy && _terminal.IsRunning &&
        string.Equals(_terminalRepository, ViewModel.RepositoryPath, StringComparison.OrdinalIgnoreCase);

    private async Task SendTerminalInputAsync(string input, int generation)
    {
        if (!CanSendTerminalInput(generation) || input.Length == 0) return;
        await _terminalInputGate.WaitAsync();
        try
        {
            if (CanSendTerminalInput(generation))
                await _terminal.SendAsync(input, CancellationToken.None);
        }
        finally { _terminalInputGate.Release(); }
    }

    private async Task ResizeTerminalAsync(int columns, int rows)
    {
        var generation = _terminalGeneration;
        if (!_terminal.IsRunning || _lastTerminalSize == (columns, rows)) return;
        await _terminalInputGate.WaitAsync();
        try
        {
            if (_terminalGeneration != generation || !_terminal.IsRunning || _lastTerminalSize == (columns, rows)) return;
            await _terminal.ResizeAsync(columns, rows, CancellationToken.None);
            _lastTerminalSize = (columns, rows);
        }
        catch (InvalidOperationException) when (!_terminal.IsRunning) { }
        finally { _terminalInputGate.Release(); }
    }

    private void TerminalCopy_Click(object sender, RoutedEventArgs e) =>
        PostTerminal(new { type = "copy", generation = _terminalGeneration });

    private async void TerminalPaste_Click(object sender, RoutedEventArgs e)
    {
        try { await PasteTerminalAsync(_terminalGeneration); }
        catch (Exception ex) { ShowError(ex.Message); }
    }

    private async Task PasteTerminalAsync(int generation)
    {
        if (!CanSendTerminalInput(generation)) return;
        var clipboard = Clipboard.GetContent();
        if (!clipboard.Contains(StandardDataFormats.Text)) return;
        var data = await clipboard.GetTextAsync();
        if (!CanSendTerminalInput(generation)) return;
        if (data.Length > MaxTerminalInputCharacters)
        {
            ShowError("Clipboard text is too large to paste safely into the terminal.");
            return;
        }
        PostTerminal(new { type = "paste", generation, data });
        PostTerminal(new { type = "focus", generation });
    }

    private void TerminalClear_Click(object sender, RoutedEventArgs e) =>
        PostTerminal(new { type = "clear", generation = _terminalGeneration });

    private void PostTerminal<T>(T message)
    {
        if (!_terminalRendererIsReady || TerminalWebView.CoreWebView2 is not { } core) return;
        try { core.PostWebMessageAsJson(JsonSerializer.Serialize(message)); }
        catch (Exception ex) when (ex is InvalidOperationException or System.Runtime.InteropServices.COMException)
        {
            _terminalRendererIsReady = false;
            ShowError("The terminal renderer stopped responding. Open a new session to recover.");
        }
    }

    private void RefreshTerminalSurface()
    {
        if (TerminalState is null) return;
        var current = ViewModel.RepositoryPath;
        // Never allow keystrokes or clipboard input to continue in a previously selected repository.
        if (_terminal.IsRunning && !_terminalOperationBusy && !string.Equals(_terminalRepository, current, StringComparison.OrdinalIgnoreCase))
        {
            _ = StopTerminalAsync();
            return;
        }
        TerminalDirectory.Text = current ?? "Open a repository to start PowerShell";
        TerminalStartButton.IsEnabled = !string.IsNullOrWhiteSpace(current) && !_terminalOperationBusy;
        TerminalStopButton.IsEnabled = _terminal.IsRunning && !_terminalOperationBusy;
        TerminalExternalButton.IsEnabled = !string.IsNullOrWhiteSpace(current);
        TerminalState.Text = _terminalOperationBusy ? "Starting / stopping…" :
            _terminalFailure is not null ? _terminalFailure : _terminal.IsRunning ? "Running · PowerShell" : _terminal.ExitCode is int code ? $"Exited ({code})" : "Stopped";

        if (!_terminalRendererIsReady || _terminalOperationBusy) return;
        if (_terminal.TryTakeRendererOutput(out var output, out var reset))
        {
            if (reset) output = "[Terminal output backlog exceeded the limit; start a new session if necessary.]\r\n" + output;
            PostTerminal(new { type = "output", generation = _terminalGeneration, data = output, reset });
        }
        if (_terminalLastRunning != _terminal.IsRunning)
        {
            _terminalLastRunning = _terminal.IsRunning;
            PostTerminal(new { type = "session", generation = _terminalGeneration, running = _terminal.IsRunning, reset = false });
        }
    }
}

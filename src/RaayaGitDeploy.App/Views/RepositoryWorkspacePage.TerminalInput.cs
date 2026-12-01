using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Input;
using Windows.System;

namespace RaayaGitDeploy.App.Views;

public sealed partial class RepositoryWorkspacePage
{
    private (int Columns, int Rows)? _lastTerminalSize;
    private bool _terminalOperationBusy;
    private const int MaxTerminalHistory = 100;
    private readonly List<string> _terminalInputHistory = [];
    private int _terminalInputHistoryIndex;
    private string _terminalInputDraft = string.Empty;

    private async void TerminalInput_KeyDown(object sender, KeyRoutedEventArgs e)
    {
        var controlDown = (Microsoft.UI.Input.InputKeyboardSource.GetKeyStateForCurrentThread(VirtualKey.Control) & Windows.UI.Core.CoreVirtualKeyStates.Down) != 0;

        if (e.Key == VirtualKey.C && controlDown)
        {
            // Preserve the normal editor-grade copy gesture when input text is selected.
            // Ctrl+C only becomes a terminal interrupt when there is no local selection to copy.
            if (TerminalInput.SelectionLength > 0)
                return;

            e.Handled = true;
            try
            {
                if (_terminal.IsRunning)
                    await _terminal.SendAsync("\u0003", CancellationToken.None);
            }
            catch (Exception ex)
            {
                ShowError(ex.Message);
            }
            return;
        }

        if (e.Key == VirtualKey.L && controlDown)
        {
            e.Handled = true;
            _terminal.ClearOutput();
            TerminalOutput.Text = string.Empty;
            TerminalScrollViewer.ChangeView(null, 0, null, disableAnimation: true);
            return;
        }

        if (e.Key is VirtualKey.Up or VirtualKey.Down)
        {
            e.Handled = true;
            NavigateTerminalInputHistory(e.Key == VirtualKey.Up ? -1 : 1);
            return;
        }

        if (e.Key != VirtualKey.Enter)
            return;

        e.Handled = true;
        TerminalSend_Click(sender, e);
    }

    private void RememberTerminalCommand(string command)
    {
        if (!string.IsNullOrWhiteSpace(command) &&
            (_terminalInputHistory.Count == 0 || !string.Equals(_terminalInputHistory[^1], command, StringComparison.Ordinal)))
            _terminalInputHistory.Add(command);
        if (_terminalInputHistory.Count > MaxTerminalHistory) _terminalInputHistory.RemoveAt(0);
        _terminalInputHistoryIndex = _terminalInputHistory.Count;
        _terminalInputDraft = string.Empty;
    }

    private void ResetTerminalHistory()
    {
        _terminalInputHistory.Clear();
        _terminalInputHistoryIndex = 0;
        _terminalInputDraft = string.Empty;
    }

    private void NavigateTerminalInputHistory(int delta)
    {
        if (_terminalInputHistory.Count == 0)
            return;

        if (delta < 0 && _terminalInputHistoryIndex == _terminalInputHistory.Count)
            _terminalInputDraft = TerminalInput.Text;

        _terminalInputHistoryIndex = Math.Clamp(
            _terminalInputHistoryIndex + delta,
            0,
            _terminalInputHistory.Count);

        TerminalInput.Text = _terminalInputHistoryIndex == _terminalInputHistory.Count
            ? _terminalInputDraft
            : _terminalInputHistory[_terminalInputHistoryIndex];
        TerminalInput.SelectionStart = TerminalInput.Text.Length;
    }

    private async void TerminalSurface_SizeChanged(object sender, SizeChangedEventArgs e) =>
        await ResizeTerminalAsync(e.NewSize.Width, e.NewSize.Height);

    private async Task ResizeTerminalAsync(double width, double height)
    {
        if (!_terminal.IsRunning || width <= 0 || height <= 0)
            return;

        // Consolas at 13px is roughly 8x17 device-independent pixels per cell.
        // Keep the estimate conservative so wrapping is stable while the pane is resized.
        var columns = Math.Max(20, (int)Math.Floor(width / 8d));
        var rows = Math.Max(5, (int)Math.Floor(height / 17d));
        var size = (Columns: columns, Rows: rows);
        if (_lastTerminalSize == size)
            return;

        try
        {
            await _terminal.ResizeAsync(columns, rows, CancellationToken.None);
            _lastTerminalSize = size;
        }
        catch (Exception ex)
        {
            ShowError(ex.Message);
        }
    }
}

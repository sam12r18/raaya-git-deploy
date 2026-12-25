using RaayaGitDeploy.Core.Terminal;
using System.Text;

namespace RaayaGitDeploy.Presentation.Terminal;

public sealed class TerminalViewModel : IAsyncDisposable
{
    private readonly ITerminalSessionFactory _sessionFactory;
    private readonly object _outputGate = new();
    public const int MaxScrollbackCharacters = 250_000;
    public const int MaxSavedCommandSourceCharacters = 8192;
    public const int MaxSavedCommandTransportCharacters = 16384;
    public const string InvalidSavedCommandMessage = "Use a PowerShell command or script without unsupported control characters (up to 8,192 source characters and 16,384 encoded line characters).";
    private static readonly UTF8Encoding StrictUtf8 = new(false, true);
    private readonly TerminalTranscript _transcript = new(MaxScrollbackCharacters);
    private bool _outputChanged;
    // The full VT stream feeds the renderer; the old plain transcript stays useful for diagnostics.
    public const int MaxRendererPendingCharacters = 1_000_000;
    private readonly StringBuilder _rendererOutput = new();
    private bool _rendererOverflow;
    private ITerminalSession? _session;
    private string? _repositoryPath;
    private long _lastPromptSerial;
    private long _blockedPromptSerial;
    private long _terminalRevision;
    private long _rendererOutputRevision;
    private bool _shortcutPromptReady;
    private bool _partialTerminalInput;
    private string? _shortcutPromptDirectory;
    // Fixed diagnostic labels only: never copy command text, paths, prompt tokens,
    // VT streams, or other shell content into UI diagnostics or logs.
    private string _promptDiagnostic = "No shell output yet.";
    public string ShortcutPromptDiagnostic
    {
        get
        {
            lock (_outputGate)
                return _partialTerminalInput ? "Unfinished keyboard input." :
                    _shortcutPromptReady ? "Prompt recognized." : _promptDiagnostic;
        }
    }

    public string? ReadyShortcutDirectory
    {
        get
        {
            lock (_outputGate)
                return IsRunning && _shortcutPromptReady && !_partialTerminalInput ? _shortcutPromptDirectory : null;
        }
    }

    public long CurrentPromptCheckRevision
    {
        get { lock (_outputGate) return _terminalRevision; }
    }

    public bool CanRunSavedCommand => IsSameDirectory(ReadyShortcutDirectory, _repositoryPath);
    public bool CanRunSavedCommandIn(string? directory) => IsSameDirectory(ReadyShortcutDirectory, directory);

    public TerminalViewModel(ITerminalSessionFactory sessionFactory)
    {
        _sessionFactory = sessionFactory ?? throw new ArgumentNullException(nameof(sessionFactory));
    }

    public TerminalViewModel CreateSibling() => new(_sessionFactory);

    public string Output { get; private set; } = string.Empty;
    public bool IsRunning => _session?.State == TerminalSessionState.Running;
    public int? ExitCode { get; private set; }

    public void SetRepository(string repositoryPath)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(repositoryPath);
        if (_session is not null)
            throw new InvalidOperationException("Use SwitchRepositoryAsync while a terminal session exists.");

        _repositoryPath = repositoryPath;
        ResetOutput();
        ExitCode = null;
    }

    public async Task SwitchRepositoryAsync(string repositoryPath, CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(repositoryPath);
        await ReleaseSessionAsync(stopRunning: true, cancellationToken).ConfigureAwait(false);
        _repositoryPath = repositoryPath;
        ResetOutput();
        ExitCode = null;
    }

    public async Task StartAsync(CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(_repositoryPath))
            throw new InvalidOperationException("Select a repository before starting the terminal.");
        if (IsRunning)
            throw new InvalidOperationException("The terminal is already running.");
        if (_session is not null)
            await ReleaseSessionAsync(stopRunning: false, cancellationToken).ConfigureAwait(false);

        lock (_outputGate) { _lastPromptSerial = _blockedPromptSerial = 0; _terminalRevision++; _shortcutPromptReady = _partialTerminalInput = false; _promptDiagnostic = "Waiting for first shell output."; }
        var session = _sessionFactory.Create();
        Attach(session);
        _session = session;
        ExitCode = null;

        try
        {
            await session.StartAsync(_repositoryPath, cancellationToken).ConfigureAwait(false);
        }
        catch
        {
            Detach(session);
            _session = null;
            await session.DisposeAsync().ConfigureAwait(false);
            throw;
        }
    }

    public Task SendAsync(string input, CancellationToken cancellationToken)
    {
        if (!IsRunning || _session is null)
            throw new InvalidOperationException("Start the terminal before sending input.");
        lock (_outputGate)
        {
            // xterm's CPR/DA and DECSET 1004 focus reports are terminal protocol,
            // not typed command text. Forward them unchanged without consuming a prompt.
            if (!IsTerminalDeviceReply(input) && input.Length > 0)
            {
                _terminalRevision++;
                _blockedPromptSerial = _lastPromptSerial;
                _shortcutPromptReady = false;
                _partialTerminalInput = input[^1] is not ('\r' or '\n' or '\u0003');
                _promptDiagnostic = "Waiting for new prompt after keyboard input.";
            }
        }
        return _session.WriteAsync(input, cancellationToken);
    }

    // Caller serializes terminal input and rechecks the selected live tab before invoking.
    public Task<bool> TrySendSavedCommandAsync(string command, CancellationToken cancellationToken) =>
        TrySendSavedCommandAsync(command, _repositoryPath, cancellationToken);

    public async Task<bool> TrySendSavedCommandAsync(string command, string? expectedDirectory, CancellationToken cancellationToken, long? verifiedRevision = null)
    {
        if (!TryPrepareSavedCommand(command, out var terminalLine)) return false;
        ITerminalSession session;
        lock (_outputGate)
        {
            if (!IsRunning || !_shortcutPromptReady || _partialTerminalInput || _session is null ||
                (verifiedRevision is long expectedRevision && expectedRevision != _terminalRevision) ||
                !IsSameDirectory(_shortcutPromptDirectory, expectedDirectory)) return false;
            session = _session;
            _terminalRevision++;
            _blockedPromptSerial = _lastPromptSerial;
            _shortcutPromptReady = false;
            _promptDiagnostic = "Waiting for new prompt after command.";
        }
        // One complete PowerShell expression, one PTY write, one Enter.
        // Never paste multiline script source or append a second interactive input line.
        await session.WriteAsync(terminalLine + "\r", cancellationToken).ConfigureAwait(false);
        return true;
    }

    public static bool IsSafeShortcutLine(string? command) =>
        !string.IsNullOrWhiteSpace(command) && command.Length <= MaxSavedCommandSourceCharacters &&
        !command.Any(char.IsControl) && !command.Contains('\u2028') && !command.Contains('\u2029');

    public static bool TryPrepareSavedCommand(string? source, out string terminalLine)
    {
        terminalLine = string.Empty;
        if (string.IsNullOrWhiteSpace(source) || source.Length > MaxSavedCommandSourceCharacters) return false;
        try
        {
            // Validate Unicode even for the unchanged single-line transport.
            _ = StrictUtf8.GetByteCount(source);
            if (IsSafeShortcutLine(source))
            {
                terminalLine = source;
                return true;
            }

            // Multiline source can contain ordinary indentation and line endings,
            // but never other controls or alternate Unicode line separators.
            if (!source.Contains('\r') && !source.Contains('\n')) return false;
            if (source.Any(ch => (char.IsControl(ch) && ch is not ('\r' or '\n' or '\t')) ||
                ch is '\u2028' or '\u2029')) return false;

            // Base64 is transport encoding, not encryption. A fixed ASCII PowerShell
            // expression reconstructs exact UTF-8 source and dot-sources the resulting
            // ScriptBlock in the current shell scope. The script is parsed as a whole,
            // not as a sequence of potentially interactive stdin responses.
            var encoded = Convert.ToBase64String(StrictUtf8.GetBytes(source));
            var line = ". ([scriptblock]::Create([System.Text.Encoding]::UTF8.GetString([System.Convert]::FromBase64String('" +
                encoded + "'))))";
            if (line.Length > MaxSavedCommandTransportCharacters) return false;
            terminalLine = line;
            return true;
        }
        catch (EncoderFallbackException) { return false; }
    }

    public static bool IsSameDirectory(string? first, string? second)
    {
        if (string.IsNullOrWhiteSpace(first) || string.IsNullOrWhiteSpace(second) ||
            !Path.IsPathFullyQualified(first) || !Path.IsPathFullyQualified(second)) return false;
        try
        {
            return string.Equals(Path.TrimEndingDirectorySeparator(Path.GetFullPath(first)),
                Path.TrimEndingDirectorySeparator(Path.GetFullPath(second)),
                OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal);
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or IOException) { return false; }
    }

    private static bool IsTerminalDeviceReply(string input) =>
        System.Text.RegularExpressions.Regex.IsMatch(input, @"\A\x1b\[(?:[0-9]+;[0-9]+R|[?=>]?[0-9;]+c|0n|I|O)\z",
            System.Text.RegularExpressions.RegexOptions.CultureInvariant);

    // The full xterm buffer (not the simplified diagnostic transcript) supplies the
    // normal-screen cursor line after its VT write has completed. A revision ties
    // that evidence to the exact latest stream and rejects stale replies after input.
    public bool ObserveRenderedPrompt(long revision, string? cursorLine)
    {
        lock (_outputGate)
        {
            if (revision != _terminalRevision || revision != _rendererOutputRevision || !IsRunning)
            {
                if (!_shortcutPromptReady) _promptDiagnostic = "Renderer snapshot is not current.";
                return false;
            }
            _shortcutPromptReady = false;
            var token = _session?.ShortcutPromptToken;
            if (token is null) { _promptDiagnostic = "Shell prompt identity unavailable."; return false; }
            if (cursorLine is null || cursorLine.Length > 16384)
            { _promptDiagnostic = "No empty normal-screen cursor line."; return false; }
            var line = cursorLine.TrimEnd(' ');
            if (!line.StartsWith("PS ", StringComparison.Ordinal) || !line.EndsWith("]>", StringComparison.Ordinal))
            { _promptDiagnostic = "Cursor line is not a recognized prompt."; return false; }
            var marker = " [RD-" + token + ":";
            var index = line.LastIndexOf(marker, StringComparison.Ordinal);
            if (index <= 3 || !long.TryParse(line.AsSpan(index + marker.Length, line.Length - index - marker.Length - 2),
                System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out var serial) || serial <= 0)
            { _promptDiagnostic = "Prompt marker is invalid."; return false; }
            var directory = line[3..index];
            if (!IsSameDirectory(directory, directory) || serial < _lastPromptSerial)
            { _promptDiagnostic = "Prompt directory or sequence is invalid."; return false; }
            if (serial > _lastPromptSerial)
            {
                _lastPromptSerial = serial;
                _shortcutPromptDirectory = directory;
            }
            if (!IsSameDirectory(directory, _shortcutPromptDirectory) || _partialTerminalInput ||
                serial <= _blockedPromptSerial)
            { _promptDiagnostic = "Waiting for an unused prompt."; return false; }
            return _shortcutPromptReady = true;
        }
    }

    // A renderer reload/clear can no longer prove the current cursor. Only new output
    // with an unconsumed prompt serial may restore readiness.
    public void InvalidateRenderedPrompt()
    {
        lock (_outputGate)
        {
            _terminalRevision++;
            _shortcutPromptReady = false;
            _blockedPromptSerial = _lastPromptSerial;
            _promptDiagnostic = "Renderer changed; waiting for new prompt.";
        }
    }

    public Task ResizeAsync(int columns, int rows, CancellationToken cancellationToken)
    {
        if (!IsRunning || _session is null)
            throw new InvalidOperationException("Start the terminal before resizing it.");
        return _session.ResizeAsync(columns, rows, cancellationToken);
    }

    public bool TryTakeOutputSnapshot(out string output)
    {
        lock (_outputGate)
        {
            output = Output;
            if (!_outputChanged) return false;
            _outputChanged = false;
            return true;
        }
    }

    public bool TryTakeRendererOutput(out string output, out bool reset) => TryTakeRendererOutput(out output, out reset, out _);

    public bool TryTakeRendererOutput(out string output, out bool reset, out long revision)
    {
        lock (_outputGate)
        {
            reset = _rendererOverflow;
            revision = _rendererOutputRevision;
            output = _rendererOutput.ToString();
            _rendererOutput.Clear();
            _rendererOverflow = false;
            return reset || output.Length > 0;
        }
    }

    public void ClearOutput() => ResetOutput();

    public async Task StopAsync(CancellationToken cancellationToken)
    {
        if (_session?.State == TerminalSessionState.Running)
            await _session.StopAsync(cancellationToken).ConfigureAwait(false);
    }

    public async ValueTask DisposeAsync() =>
        await ReleaseSessionAsync(stopRunning: true, CancellationToken.None).ConfigureAwait(false);

    private void Attach(ITerminalSession session)
    {
        session.OutputReceived += OnOutputReceived;
        session.Exited += OnExited;
    }

    private void Detach(ITerminalSession session)
    {
        session.OutputReceived -= OnOutputReceived;
        session.Exited -= OnExited;
    }

    private void OnOutputReceived(object? sender, string text)
    {
        lock (_outputGate)
        {
            _rendererOutputRevision = ++_terminalRevision;
            _shortcutPromptReady = false;
            _promptDiagnostic = "Waiting for current renderer snapshot.";
            // Never strip, replay or re-encode ANSI. The terminal emulator maintains its own screen.
            // If a renderer is offline or overwhelmed, discard the whole pending stream and signal reset
            // rather than splice an arbitrary escape sequence into the next batch.
            if (_rendererOutput.Length + text.Length > MaxRendererPendingCharacters)
            {
                _rendererOutput.Clear();
                _rendererOverflow = true;
            }
            else
                _rendererOutput.Append(text);

            _transcript.Append(text);
            Output = _transcript.Text;
            _outputChanged = true;
        }
    }

    private void OnExited(object? sender, int exitCode) => ExitCode = exitCode;

    private void ResetOutput()
    {
        lock (_outputGate)
        {
            _terminalRevision++;
            _shortcutPromptReady = false;
            _blockedPromptSerial = _lastPromptSerial;
            _promptDiagnostic = "No shell output yet.";
            _transcript.Clear();
            _rendererOutput.Clear();
            _rendererOverflow = false;
            Output = string.Empty;
            _outputChanged = false;
            _shortcutPromptReady = false;
        }
    }

    private async Task ReleaseSessionAsync(bool stopRunning, CancellationToken cancellationToken)
    {
        var session = _session;
        if (session is null) return;
        try
        {
            if (stopRunning && session.State == TerminalSessionState.Running)
                await session.StopAsync(cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            Detach(session);
            _session = null;
            await session.DisposeAsync().ConfigureAwait(false);
        }
    }
}
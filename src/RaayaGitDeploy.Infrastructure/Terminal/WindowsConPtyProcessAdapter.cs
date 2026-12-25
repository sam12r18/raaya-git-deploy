using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using Microsoft.Win32.SafeHandles;

namespace RaayaGitDeploy.Infrastructure.Terminal;

/// <summary>
/// Native Windows pseudoconsole. ConPTY pipes carry UTF-8 VT data and raw input.
/// The UI owns rendering; this adapter does not pretend redirected stdio is a terminal.
/// </summary>
public sealed class WindowsConPtyProcessAdapter : ITerminalProcessAdapter
{
    private readonly object _gate = new();
    private readonly SemaphoreSlim _writeGate = new(1, 1);
    private IntPtr _console;
    private SafeFileHandle? _process;
    private FileStream? _input;
    private FileStream? _output;
    private Task? _readTask;
    private Task? _exitTask;
    private uint _processId;
    private bool _disposed;

    public string ShortcutPromptToken { get; } = Guid.NewGuid().ToString("N")[..8];
    public event EventHandler<string>? OutputReceived;
    public event EventHandler<int>? Exited;

    public Task StartAsync(string workingDirectory, CancellationToken cancellationToken)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        cancellationToken.ThrowIfCancellationRequested();
        if (!OperatingSystem.IsWindowsVersionAtLeast(10, 0, 17763))
            throw new PlatformNotSupportedException("Windows ConPTY requires Windows 10 version 1809 or later.");
        if (_process is not null) throw new InvalidOperationException("Terminal is already started.");
        if (!Directory.Exists(workingDirectory)) throw new DirectoryNotFoundException(workingDirectory);

        SafeFileHandle? readInput = null, writeInput = null, readOutput = null, writeOutput = null;
        IntPtr attributes = IntPtr.Zero;
        bool attributesInitialized = false;
        try
        {
            if (!CreatePipe(out var inputRead, out var inputWrite, IntPtr.Zero, 0)) throw LastError("Create input pipe");
            readInput = inputRead; writeInput = inputWrite;
            if (!CreatePipe(out var outputRead, out var outputWrite, IntPtr.Zero, 0)) throw LastError("Create output pipe");
            readOutput = outputRead; writeOutput = outputWrite;
            ThrowIfFailed(CreatePseudoConsole(new Coord(120, 32), readInput, writeOutput, 0, out _console));
            readInput.Dispose(); readInput = null;
            writeOutput.Dispose(); writeOutput = null;

            _input = new FileStream(writeInput, FileAccess.Write, 4096, isAsync: false);
            writeInput = null;
            _output = new FileStream(readOutput, FileAccess.Read, 4096, isAsync: false);
            readOutput = null;
            // Keep draining the output pipe before starting/closing a pseudoconsole.
            var outputStream = _output;
            _readTask = Task.Run(() => ReadOutput(outputStream));

            nuint size = 0;
            _ = InitializeProcThreadAttributeList(IntPtr.Zero, 1, 0, ref size);
            if (size == 0) throw LastError("Size process attribute list");
            attributes = Marshal.AllocHGlobal(checked((nint)size));
            if (!InitializeProcThreadAttributeList(attributes, 1, 0, ref size)) throw LastError("Initialize process attribute list");
            attributesInitialized = true;
            if (!UpdateProcThreadAttribute(attributes, 0, (nuint)0x00020016, _console, (nuint)IntPtr.Size, IntPtr.Zero, IntPtr.Zero))
                throw LastError("Attach pseudoconsole");
            var startup = new StartupInfoEx { Info = new StartupInfo { Size = Marshal.SizeOf<StartupInfoEx>() }, Attributes = attributes };
            var executable = Path.Combine(Environment.SystemDirectory, "WindowsPowerShell", "v1.0", "powershell.exe");
            // A visible, per-process, monotonic prompt identifier distinguishes a fresh
            // top-level prompt from echoed commands or previous scrollback. No helper process.
            var promptScript = "$global:RaayaPromptSerial=0; function global:prompt { "
                + "$global:RaayaPromptSerial++; "
                + "if ($NestedPromptLevel -eq 0 -and (Get-Location).Provider.Name -eq 'FileSystem') { "
                + "'PS ' + (Get-Location).Path + ' [RD-" + ShortcutPromptToken + ":' + $global:RaayaPromptSerial + ']> ' "
                + "} else { 'PS ' + (Get-Location).Path + ('>' * ($NestedPromptLevel + 1)) + ' ' } }";
            var command = new StringBuilder($"\"{executable}\" -NoLogo -NoProfile -NoExit -Command \"{promptScript}\"");
            if (!CreateProcessW(executable, command, IntPtr.Zero, IntPtr.Zero, false,
                    0x00080000, IntPtr.Zero, workingDirectory, ref startup, out var info))
                throw LastError("Start PowerShell in ConPTY");
            using var thread = new SafeFileHandle(info.Thread, ownsHandle: true);
            _process = new SafeFileHandle(info.Process, ownsHandle: true);
            _processId = info.ProcessId;
            var process = _process;
            _exitTask = Task.Run(() => MonitorExit(process));
            return Task.CompletedTask;
        }
        catch
        {
            _input?.Dispose(); _input = null;
            CloseConsole();
            _output?.Dispose(); _output = null;
            throw;
        }
        finally
        {
            if (attributesInitialized) DeleteProcThreadAttributeList(attributes);
            if (attributes != IntPtr.Zero) Marshal.FreeHGlobal(attributes);
            readInput?.Dispose(); writeInput?.Dispose(); readOutput?.Dispose(); writeOutput?.Dispose();
        }
    }

    public async Task WriteAsync(string input, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(input);
        await _writeGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            var stream = _input ?? throw new InvalidOperationException("Terminal is not running.");
            var bytes = Encoding.UTF8.GetBytes(input);
            await Task.Run(() =>
            {
                cancellationToken.ThrowIfCancellationRequested();
                stream.Write(bytes, 0, bytes.Length);
                stream.Flush();
            }, cancellationToken).ConfigureAwait(false);
        }
        finally { _writeGate.Release(); }
    }

    public Task ResizeAsync(int columns, int rows, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (columns is < 1 or > short.MaxValue || rows is < 1 or > short.MaxValue)
            throw new ArgumentOutOfRangeException(nameof(columns));
        lock (_gate)
        {
            if (_console == IntPtr.Zero) throw new InvalidOperationException("Terminal is not running.");
            ThrowIfFailed(ResizePseudoConsole(_console, new Coord((short)columns, (short)rows)));
        }
        return Task.CompletedTask;
    }

    public async Task StopAsync(CancellationToken cancellationToken)
    {
        var process = _process;
        if (process is null || _exitTask is null) return;
        if (!_exitTask.IsCompleted && WaitForSingleObject(process, 0) == 0x102)
        {
            // Stop is explicit and bounded; do not queue an 'exit' command behind a hung child.
            await Task.Run(() =>
            {
                try
                {
                    using var child = Process.GetProcessById(checked((int)_processId));
                    if (!child.HasExited) child.Kill(entireProcessTree: true);
                }
                catch (Exception ex) when (ex is ArgumentException or InvalidOperationException or Win32Exception)
                {
                    if (WaitForSingleObject(process, 0) == 0x102 && !TerminateProcess(process, 1))
                        throw LastError("Stop terminal process");
                }
            }, CancellationToken.None).ConfigureAwait(false);
        }
        await _exitTask.WaitAsync(cancellationToken).ConfigureAwait(false);
    }

    private void ReadOutput(FileStream stream)
    {
        try
        {
            using var reader = new StreamReader(stream, new UTF8Encoding(false), detectEncodingFromByteOrderMarks: false, bufferSize: 4096, leaveOpen: true);
            var buffer = new char[4096];
            int count;
            while ((count = reader.Read(buffer, 0, buffer.Length)) > 0)
                OutputReceived?.Invoke(this, new string(buffer, 0, count));
        }
        catch (IOException) { }
        catch (ObjectDisposedException) { }
    }

    private void MonitorExit(SafeFileHandle process)
    {
        _ = WaitForSingleObject(process, 0xffffffff);
        _ = GetExitCodeProcess(process, out var exitCode);
        CloseConsole();
        Exited?.Invoke(this, unchecked((int)exitCode));
    }

    private void CloseConsole()
    {
        IntPtr console;
        lock (_gate) { console = _console; _console = IntPtr.Zero; }
        if (console != IntPtr.Zero) ClosePseudoConsole(console);
    }

    public async ValueTask DisposeAsync()
    {
        if (_disposed) return;
        _disposed = true;
        try { await StopAsync(CancellationToken.None).ConfigureAwait(false); }
        finally
        {
            _input?.Dispose(); _input = null;
            CloseConsole();
            _output?.Dispose(); _output = null;
            if (_readTask is not null) await _readTask.ConfigureAwait(false);
            _process?.Dispose(); _process = null;
            _writeGate.Dispose();
        }
    }

    private static Win32Exception LastError(string operation) => new(Marshal.GetLastWin32Error(), operation);
    private static void ThrowIfFailed(int hr) { if (hr < 0) Marshal.ThrowExceptionForHR(hr); }

    [StructLayout(LayoutKind.Sequential)] private readonly struct Coord(short x, short y)
    { public readonly short X = x; public readonly short Y = y; }
    [StructLayout(LayoutKind.Sequential)] private struct StartupInfo
    {
        public int Size;
        public IntPtr Reserved, Desktop, Title;
        public int X, Y, XSize, YSize, XCountChars, YCountChars, FillAttribute, Flags;
        public short ShowWindow, Reserved2;
        public IntPtr ReservedPointer, StandardInput, StandardOutput, StandardError;
    }
    [StructLayout(LayoutKind.Sequential)] private struct StartupInfoEx
    { public StartupInfo Info; public IntPtr Attributes; }
    [StructLayout(LayoutKind.Sequential)] private struct ProcessInfo
    { public IntPtr Process, Thread; public uint ProcessId, ThreadId; }

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CreatePipe(out SafeFileHandle readPipe, out SafeFileHandle writePipe, IntPtr attributes, uint size);
    [DllImport("kernel32.dll")] private static extern int CreatePseudoConsole(Coord size, SafeFileHandle input, SafeFileHandle output, uint flags, out IntPtr console);
    [DllImport("kernel32.dll")] private static extern int ResizePseudoConsole(IntPtr console, Coord size);
    [DllImport("kernel32.dll")] private static extern void ClosePseudoConsole(IntPtr console);
    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool InitializeProcThreadAttributeList(IntPtr list, int count, int flags, ref nuint size);
    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool UpdateProcThreadAttribute(IntPtr list, uint flags, nuint attribute, IntPtr value, nuint size, IntPtr previousValue, IntPtr returnSize);
    [DllImport("kernel32.dll")] private static extern void DeleteProcThreadAttributeList(IntPtr list);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, ExactSpelling = true, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CreateProcessW(string application, StringBuilder command, IntPtr processAttributes, IntPtr threadAttributes,
        [MarshalAs(UnmanagedType.Bool)] bool inheritHandles, uint flags, IntPtr environment, string directory, ref StartupInfoEx startup, out ProcessInfo info);
    [DllImport("kernel32.dll", SetLastError = true)] private static extern uint WaitForSingleObject(SafeFileHandle handle, uint timeout);
    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetExitCodeProcess(SafeFileHandle process, out uint exitCode);
    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool TerminateProcess(SafeFileHandle process, uint exitCode);
}

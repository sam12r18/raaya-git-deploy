using RaayaGitDeploy.Core.Terminal;
using RaayaGitDeploy.Presentation.Terminal;

namespace RaayaGitDeploy.Presentation.Tests.Terminal;

public sealed class TerminalViewModelTests
{
    [Fact]
    public async Task Start_UsesRepositoryWorkingDirectory_AndStreamsOutput()
    {
        var session = new FakeTerminalSession();
        var sut = new TerminalViewModel(new FakeTerminalSessionFactory(session));
        sut.SetRepository(@"C:\work\repo");

        await sut.StartAsync(CancellationToken.None);
        session.EmitOutput("PS C:\\work\\repo> ");

        Assert.Equal(@"C:\work\repo", session.StartedWorkingDirectory);
        Assert.True(sut.IsRunning);
        Assert.Contains("PS C:\\work\\repo> ", sut.Output);
    }

    [Fact]
    public async Task SendAndResize_ForwardOnlyAfterExplicitStart()
    {
        var session = new FakeTerminalSession();
        var sut = new TerminalViewModel(new FakeTerminalSessionFactory(session));
        sut.SetRepository(@"C:\repo");

        await Assert.ThrowsAsync<InvalidOperationException>(() => sut.SendAsync("git status\r\n", CancellationToken.None));
        await sut.StartAsync(CancellationToken.None);
        await sut.SendAsync("git status\r\n", CancellationToken.None);
        await sut.ResizeAsync(132, 42, CancellationToken.None);

        Assert.Equal("git status\r\n", session.LastInput);
        Assert.Equal((132, 42), session.LastSize);
    }

    [Fact]
    public async Task RepositorySwitch_StopsOldSession_ClearsOutput_AndRequiresExplicitRestart()
    {
        var first = new FakeTerminalSession();
        var second = new FakeTerminalSession();
        var factory = new QueueTerminalSessionFactory(first, second);
        var sut = new TerminalViewModel(factory);
        sut.SetRepository(@"C:\repo-a");
        await sut.StartAsync(CancellationToken.None);
        first.EmitOutput("old output");

        await sut.SwitchRepositoryAsync(@"C:\repo-b", CancellationToken.None);

        Assert.Equal(1, first.StopCount);
        Assert.False(sut.IsRunning);
        Assert.Equal(string.Empty, sut.Output);
        Assert.Null(second.StartedWorkingDirectory);

        await sut.StartAsync(CancellationToken.None);
        Assert.Equal(@"C:\repo-b", second.StartedWorkingDirectory);
    }

    [Fact]
    public async Task Stop_AndNaturalExit_UpdateRunningState()
    {
        var first = new FakeTerminalSession();
        var second = new FakeTerminalSession();
        var sut = new TerminalViewModel(new QueueTerminalSessionFactory(first, second));
        sut.SetRepository(@"C:\repo");
        await sut.StartAsync(CancellationToken.None);

        await sut.StopAsync(CancellationToken.None);
        Assert.False(sut.IsRunning);

        await sut.StartAsync(CancellationToken.None);
        second.EmitExit(7);
        Assert.False(sut.IsRunning);
        Assert.Equal(7, sut.ExitCode);
    }

    [Fact]
    public async Task Output_is_bounded_and_control_sequences_do_not_leak_into_transcript()
    {
        var session = new FakeTerminalSession();
        var sut = new TerminalViewModel(new FakeTerminalSessionFactory(session));
        sut.SetRepository(@"C:\repo");
        await sut.StartAsync(CancellationToken.None);
        session.EmitOutput("\u001b[31");
        session.EmitOutput("mفارسی\u001b[0m\r\n");
        Assert.Equal("فارسی\n", sut.Output);
        Assert.DoesNotContain("\u001b", sut.Output, StringComparison.Ordinal);
        session.EmitOutput(new string('x', TerminalViewModel.MaxScrollbackCharacters + 100));
        Assert.True(sut.Output.Length <= TerminalViewModel.MaxScrollbackCharacters);
        sut.ClearOutput();
        Assert.Equal(string.Empty, sut.Output);
    }

    [Fact]
    public async Task Renderer_receives_raw_VT_stream_once_in_original_order()
    {
        var session = new FakeTerminalSession();
        var sut = new TerminalViewModel(new FakeTerminalSessionFactory(session));
        sut.SetRepository(@"C:\repo");
        await sut.StartAsync(CancellationToken.None);
        session.EmitOutput("\u001b[31");
        session.EmitOutput("mred\u001b[0m\r\n\u001b[?1049h");
        Assert.True(sut.TryTakeRendererOutput(out var raw, out var reset));
        Assert.False(reset);
        Assert.Equal("\u001b[31mred\u001b[0m\r\n\u001b[?1049h", raw);
        Assert.False(sut.TryTakeRendererOutput(out _, out _));
        Assert.Equal("red\n", sut.Output);
    }

    [Fact]
    public async Task Renderer_stream_is_bounded_and_reset_on_repository_switch()
    {
        var session = new FakeTerminalSession();
        var sut = new TerminalViewModel(new FakeTerminalSessionFactory(session));
        sut.SetRepository(@"C:\repo-a");
        await sut.StartAsync(CancellationToken.None);
        session.EmitOutput("old");
        session.EmitOutput(new string('x', TerminalViewModel.MaxRendererPendingCharacters + 1));
        Assert.True(sut.TryTakeRendererOutput(out var raw, out var reset));
        Assert.True(reset);
        Assert.Empty(raw);
        session.EmitOutput("old-session");
        await sut.SwitchRepositoryAsync(@"C:\repo-b", CancellationToken.None);
        Assert.False(sut.TryTakeRendererOutput(out _, out _));
    }

    [Fact]
    public async Task Workspace_keeps_two_processes_and_streams_independent_and_closes_only_requested_tab()
    {
        var first = new FakeTerminalSession();
        var second = new FakeTerminalSession();
        var prototype = new TerminalViewModel(new QueueTerminalSessionFactory(first, second));
        await using var workspace = new TerminalTabWorkspace(prototype.CreateSibling);
        var a = workspace.Add(@"C:\repo-a");
        await a.Terminal.StartAsync(CancellationToken.None);
        first.EmitOutput("first");
        var b = workspace.Add(@"C:\repo-b");
        await b.Terminal.StartAsync(CancellationToken.None);
        second.EmitOutput("second");
        Assert.Same(b, workspace.Selected);
        Assert.True(a.Terminal.IsRunning);
        Assert.True(workspace.Select(a.Id));
        Assert.Same(a, workspace.Selected);
        await a.Terminal.SendAsync("git status", CancellationToken.None);
        Assert.Equal("git status", first.LastInput);
        Assert.Null(second.LastInput);
        Assert.Equal("first", a.Terminal.Output);
        Assert.Equal("second", b.Terminal.Output);
        Assert.Equal(@"C:\repo-a", first.StartedWorkingDirectory);
        Assert.Equal(@"C:\repo-b", second.StartedWorkingDirectory);
        await workspace.CloseAsync(a.Id);
        Assert.Equal(1, first.StopCount);
        Assert.Equal(0, second.StopCount);
        Assert.Same(b, workspace.Selected);
        Assert.True(b.Terminal.IsRunning);
        Assert.False(workspace.Select(a.Id));
        await workspace.DisposeAsync();
        Assert.Equal(1, second.StopCount);
        Assert.Empty(workspace.Tabs);
    }

    [Fact]
    public async Task Workspace_dispose_closes_all_tabs_and_selection_does_not_restart_shells()
    {
        var a = new FakeTerminalSession();
        var b = new FakeTerminalSession();
        var prototype = new TerminalViewModel(new QueueTerminalSessionFactory(a, b));
        var workspace = new TerminalTabWorkspace(prototype.CreateSibling);
        var one = workspace.Add(@"C:\repo");
        await one.Terminal.StartAsync(CancellationToken.None);
        var two = workspace.Add(@"C:\repo");
        await two.Terminal.StartAsync(CancellationToken.None);
        workspace.Select(one.Id);
        workspace.Select(two.Id);
        Assert.Equal(0, a.StopCount);
        Assert.Equal(0, b.StopCount);
        await workspace.DisposeAsync();
        Assert.Equal(1, a.StopCount);
        Assert.Equal(1, b.StopCount);
        Assert.Null(workspace.Selected);
    }

    [Fact]
    public async Task Workspace_failed_new_session_does_not_stop_or_reset_existing_terminal()
    {
        var running = new FakeTerminalSession();
        var failed = new FakeTerminalSession { StartException = new InvalidOperationException("startup failed") };
        var prototype = new TerminalViewModel(new QueueTerminalSessionFactory(running, failed));
        await using var workspace = new TerminalTabWorkspace(prototype.CreateSibling);
        var first = workspace.Add(@"C:\repo");
        await first.Terminal.StartAsync(CancellationToken.None);
        running.EmitOutput("kept");
        var second = workspace.Add(@"C:\repo");
        await Assert.ThrowsAsync<InvalidOperationException>(() => second.Terminal.StartAsync(CancellationToken.None));
        Assert.False(second.Terminal.IsRunning);
        Assert.True(first.Terminal.IsRunning);
        Assert.Equal("kept", first.Terminal.Output);
        Assert.Equal(0, running.StopCount);
        Assert.Equal(1, failed.DisposeCount);
        await workspace.CloseAsync(second.Id);
        Assert.Same(first, workspace.Selected);
        Assert.True(first.Terminal.IsRunning);
    }


    [Fact]
    public async Task Shortcut_requires_fresh_rendered_prompt_and_only_sends_one_explicit_line()
    {
        var repo = Path.Combine(Path.GetTempPath(), "shortcut-repo");
        var session = new FakeTerminalSession { ShortcutPromptToken = "fixture" };
        var sut = new TerminalViewModel(new FakeTerminalSessionFactory(session));
        sut.SetRepository(repo);
        await sut.StartAsync(CancellationToken.None);
        string Prompt(long serial, string directory) => $"PS {directory} [RD-fixture:{serial}]>";
        long Render(string raw, string? line)
        {
            session.EmitOutput(raw);
            Assert.True(sut.TryTakeRendererOutput(out _, out _, out var revision));
            sut.ObserveRenderedPrompt(revision, line);
            return revision;
        }

        Render($"PS {repo}> ", $"PS {repo}> ");
        Assert.False(sut.CanRunSavedCommand);
        // Model the ConPTY redraw that left the old plain transcript's cursor wrong.
        var firstLine = Prompt(1, repo);
        var firstRevision = Render($"old\r\u001b[2K\u001b[32m{firstLine}\u001b[0m\u001b[2C", firstLine);
        Assert.True(sut.CanRunSavedCommand);
        await sut.SendAsync("\u001b[12;44R", CancellationToken.None);
        Assert.True(sut.CanRunSavedCommand); // A CPR response is not typed partial input.
        await sut.SendAsync("partial", CancellationToken.None);
        Assert.False(sut.ObserveRenderedPrompt(firstRevision, firstLine)); // Stale output revision.
        Assert.False(sut.CanRunSavedCommand);
        Render("\u001b[0m", firstLine);
        Assert.False(sut.CanRunSavedCommand); // Old prompt serial cannot re-arm.
        Render("\r\n" + Prompt(2, repo), Prompt(2, repo));
        Assert.False(sut.CanRunSavedCommand); // New marker also cannot append to partial input.
        await sut.SendAsync("\u0003", CancellationToken.None);
        Render("\r\n" + Prompt(3, repo + "-other"), Prompt(3, repo + "-other"));
        Assert.False(sut.CanRunSavedCommand);
        Assert.False(await sut.TrySendSavedCommandAsync("Get-Location", CancellationToken.None));
        Assert.True(sut.CanRunSavedCommandIn(repo + "-other"));
        Assert.True(await sut.TrySendSavedCommandAsync("Get-Location", repo + "-other", CancellationToken.None));
        Render("\r\n" + Prompt(4, repo), Prompt(4, repo) + " ");
        Assert.True(sut.CanRunSavedCommand);
        Render("\u001b[?1049h", null);
        Assert.False(sut.CanRunSavedCommand);
        Render("\u001b[?1049l", Prompt(4, repo));
        Assert.True(sut.CanRunSavedCommand);
        Assert.False(await sut.TrySendSavedCommandAsync("echo x\u001b[0m", CancellationToken.None));
        Assert.Equal("Get-Location\r", session.LastInput);
        Assert.True(await sut.TrySendSavedCommandAsync("npm run build", CancellationToken.None));
        Assert.Equal("npm run build\r", session.LastInput);
        Assert.False(await sut.TrySendSavedCommandAsync("php artisan", CancellationToken.None));
        Render("\r\n" + Prompt(5, repo), Prompt(5, repo));
        Assert.True(sut.CanRunSavedCommand);
        await sut.StopAsync(CancellationToken.None);
        Assert.False(sut.CanRunSavedCommand);
    }

    [Fact]
    public async Task ConPty_focus_reports_do_not_invalidate_empty_prompt_or_rearm_partial_input()
    {
        var repo = Path.Combine(Path.GetTempPath(), "focus-prompt");
        var session = new FakeTerminalSession { ShortcutPromptToken = "fixture" };
        await using var terminal = new TerminalViewModel(new FakeTerminalSessionFactory(session));
        terminal.SetRepository(repo);
        await terminal.StartAsync(CancellationToken.None);
        string Prompt(long serial) => $"PS {repo} [RD-fixture:{serial}]> ";

        // ConPTY enables focus reporting on startup. xterm emits CSI I or CSI O
        // synchronously during its output write, before the prompt snapshot callback.
        session.EmitOutput("\u001b[?1004h\u001b[?9001h" + Prompt(1));
        Assert.True(terminal.TryTakeRendererOutput(out _, out _, out var initialRevision));
        await terminal.SendAsync("\u001b[I", CancellationToken.None);
        Assert.Equal("\u001b[I", session.LastInput);
        Assert.Equal(initialRevision, terminal.CurrentPromptCheckRevision);
        Assert.True(terminal.ObserveRenderedPrompt(initialRevision, Prompt(1)));
        Assert.Equal("Prompt recognized.", terminal.ShortcutPromptDiagnostic);

        // Chrome blur/focus while opening the saved-command list is not typed input.
        await terminal.SendAsync("\u001b[O", CancellationToken.None);
        await terminal.SendAsync("\u001b[I", CancellationToken.None);
        Assert.Equal(initialRevision, terminal.CurrentPromptCheckRevision);
        Assert.True(terminal.CanRunSavedCommand);
        Assert.True(await terminal.TrySendSavedCommandAsync("Get-Location", repo, CancellationToken.None, initialRevision));
        Assert.Equal("Get-Location\r", session.LastInput);
        Assert.False(await terminal.TrySendSavedCommandAsync("Get-Location", repo, CancellationToken.None, initialRevision));

        session.EmitOutput(Prompt(2));
        Assert.True(terminal.TryTakeRendererOutput(out _, out _, out var secondRevision));
        Assert.True(terminal.ObserveRenderedPrompt(secondRevision, Prompt(2)));
        // A genuine keyboard sequence, or a focus-looking sequence with extra text,
        // must still disarm the shortcut. Later focus reports cannot clear that input.
        await terminal.SendAsync("\u001b[A", CancellationToken.None);
        Assert.False(terminal.CanRunSavedCommand);
        Assert.Equal("Unfinished keyboard input.", terminal.ShortcutPromptDiagnostic);
        await terminal.SendAsync("\u001b[O", CancellationToken.None);
        Assert.False(terminal.CanRunSavedCommand);
        Assert.False(terminal.ObserveRenderedPrompt(secondRevision, Prompt(2)));
        await terminal.SendAsync("\u0003", CancellationToken.None);
        session.EmitOutput(Prompt(3));
        Assert.True(terminal.TryTakeRendererOutput(out _, out _, out var thirdRevision));
        Assert.True(terminal.ObserveRenderedPrompt(thirdRevision, Prompt(3)));
        await terminal.SendAsync("\u001b[Iextra", CancellationToken.None);
        Assert.False(terminal.CanRunSavedCommand);
        await terminal.SendAsync("\u001b[I", CancellationToken.None);
        session.EmitOutput(Prompt(4));
        Assert.True(terminal.TryTakeRendererOutput(out _, out _, out var fourthRevision));
        Assert.False(terminal.ObserveRenderedPrompt(fourthRevision, Prompt(4)));
        Assert.False(await terminal.TrySendSavedCommandAsync("Get-Location", repo, CancellationToken.None, fourthRevision));
    }

    [Fact]
    public async Task Explicit_visible_prompt_check_cannot_survive_input_or_renderer_reset()
    {
        var repo = Path.Combine(Path.GetTempPath(), "prompt-check");
        var session = new FakeTerminalSession { ShortcutPromptToken = "fixture" };
        await using var terminal = new TerminalViewModel(new FakeTerminalSessionFactory(session));
        terminal.SetRepository(repo);
        await terminal.StartAsync(CancellationToken.None);
        string Prompt(long serial) => $"PS {repo} [RD-fixture:{serial}]> ";
        long Render(long serial)
        {
            session.EmitOutput(Prompt(serial));
            Assert.True(terminal.TryTakeRendererOutput(out _, out _, out var revision));
            Assert.True(terminal.ObserveRenderedPrompt(revision, Prompt(serial)));
            return revision;
        }

        var first = Render(1);
        Assert.Equal(first, terminal.CurrentPromptCheckRevision);
        terminal.InvalidateRenderedPrompt();
        Assert.False(terminal.ObserveRenderedPrompt(first, Prompt(1)));
        Assert.False(await terminal.TrySendSavedCommandAsync("Get-Location", repo, CancellationToken.None, first));
        Assert.Null(session.LastInput);

        var second = Render(2);
        // User input while the manager awaits its snapshot invalidates the checked revision.
        await terminal.SendAsync("partial", CancellationToken.None);
        Assert.False(terminal.ObserveRenderedPrompt(second, Prompt(2)));
        Assert.False(await terminal.TrySendSavedCommandAsync("Get-Location", repo, CancellationToken.None, second));
        await terminal.SendAsync("\r", CancellationToken.None);
        var third = Render(3);
        Assert.False(await terminal.TrySendSavedCommandAsync("Get-Location", repo, CancellationToken.None, second));
        // Even fresh output without user input changes the checked revision.
        var fourth = Render(4);
        Assert.False(await terminal.TrySendSavedCommandAsync("Get-Location", repo, CancellationToken.None, third));
        Assert.True(await terminal.TrySendSavedCommandAsync("Get-Location", repo, CancellationToken.None, fourth));
        Assert.Equal("Get-Location\r", session.LastInput);
        Assert.False(await terminal.TrySendSavedCommandAsync("Get-Location", repo, CancellationToken.None, fourth));
    }

    [Fact]
    public async Task Multiline_saved_script_is_a_single_atomic_shell_input()
    {
        var repo = Path.Combine(Path.GetTempPath(), "multiline");
        var session = new FakeTerminalSession { ShortcutPromptToken = "fixture" };
        await using var terminal = new TerminalViewModel(new FakeTerminalSessionFactory(session));
        terminal.SetRepository(repo);
        await terminal.StartAsync(CancellationToken.None);
        string Prompt(long serial) => $"PS {repo} [RD-fixture:{serial}]> ";
        long Render(long serial)
        {
            session.EmitOutput(Prompt(serial));
            Assert.True(terminal.TryTakeRendererOutput(out _, out _, out var revision));
            Assert.True(terminal.ObserveRenderedPrompt(revision, Prompt(serial)));
            return revision;
        }

        // Synthetic only: an interactive prompt followed by code must never receive
        // the next source lines as stdin. Preserve quotes, here-string, Unicode,
        // backtick continuation, comments, tabs, and exact mixed newline sequence.
        const string script = "  # comment\r\n\t$answer = Read-Host 'fixture'\n$h = @'\r\nسلام 'quoted' \"text\" $literal\r\n'@\r\n$number = 1 + `\r\n 2\r\n# trailing comment\n";
        var first = Render(1);
        Assert.False(await terminal.TrySendSavedCommandAsync(script, repo + "-other", CancellationToken.None, first));
        Assert.Null(session.LastInput);
        Assert.True(await terminal.TrySendSavedCommandAsync(script, repo, CancellationToken.None, first));
        Assert.Equal(1, session.WriteCount);
        var input = Assert.IsType<string>(session.LastInput);
        Assert.EndsWith("\r", input);
        Assert.DoesNotContain('\r', input[..^1]);
        Assert.DoesNotContain('\n', input);
        Assert.DoesNotContain("Read-Host", input); // not raw pasted script lines
        const string prefix = ". ([scriptblock]::Create([System.Text.Encoding]::UTF8.GetString([System.Convert]::FromBase64String('";
        const string suffix = "'))))";
        Assert.StartsWith(prefix, input);
        Assert.EndsWith(suffix + "\r", input);
        var base64 = input[prefix.Length..^(suffix.Length + 1)];
        Assert.Equal(script, System.Text.Encoding.UTF8.GetString(Convert.FromBase64String(base64)));
        Assert.False(await terminal.TrySendSavedCommandAsync(script, repo, CancellationToken.None, first));
        Assert.Equal(input, session.LastInput);
        Assert.Equal(1, session.WriteCount);
        var second = Render(2);
        Assert.False(await terminal.TrySendSavedCommandAsync(script, repo, CancellationToken.None, first));
        await terminal.SendAsync("partial", CancellationToken.None);
        Assert.False(await terminal.TrySendSavedCommandAsync(script, repo, CancellationToken.None, second));
        Assert.Equal("partial", session.LastInput);
    }

    [Fact]
    public void Saved_script_transport_is_bounded_and_rejects_unsupported_controls()
    {
        const string direct = "  Write-Output 'same'  ";
        Assert.True(TerminalViewModel.TryPrepareSavedCommand(direct, out var unchanged));
        Assert.Equal(direct, unchanged);
        Assert.True(TerminalViewModel.TryPrepareSavedCommand("# comment\r\n\tGet-Location\r\n", out var encoded));
        Assert.DoesNotContain('\r', encoded);
        Assert.DoesNotContain('\n', encoded);
        Assert.False(TerminalViewModel.TryPrepareSavedCommand("  \r\n\t ", out _));
        Assert.False(TerminalViewModel.TryPrepareSavedCommand("echo x\u001b[0m\n", out _));
        Assert.False(TerminalViewModel.TryPrepareSavedCommand("echo x\u0003\n", out _));
        Assert.False(TerminalViewModel.TryPrepareSavedCommand("echo x\u0000\n", out _));
        Assert.False(TerminalViewModel.TryPrepareSavedCommand("echo x\u2028\n", out _));
        Assert.False(TerminalViewModel.TryPrepareSavedCommand("echo x\u2029\n", out _));
        Assert.False(TerminalViewModel.TryPrepareSavedCommand("echo x\ud800\n", out _));
        Assert.False(TerminalViewModel.TryPrepareSavedCommand(new string('x', TerminalViewModel.MaxSavedCommandSourceCharacters + 1), out _));
        Assert.False(TerminalViewModel.TryPrepareSavedCommand(new string('ش', TerminalViewModel.MaxSavedCommandSourceCharacters - 1) + "\n", out _));
    }

    [Fact]
    public async Task Legacy_separate_process_executor_rejects_multiline_before_starting_any_shell()
    {
        var session = new FakeTerminalSession();
        var executor = new RaayaGitDeploy.Presentation.Commands.TerminalCommandExecutionService(new FakeTerminalSessionFactory(session));
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            executor.ExecuteAsync("Read-Host 'fixture'\r\nWrite-Output 'later'", Path.GetTempPath(), CancellationToken.None));
        Assert.Null(session.StartedWorkingDirectory);
        Assert.Null(session.LastInput);
    }

    [Fact]
    public async Task Encoded_command_runs_in_current_scope_in_real_windows_powershell()
    {
        if (!OperatingSystem.IsWindows()) { Assert.Skip("Real Windows PowerShell fixture requires Windows."); return; }
        // Fixed synthetic source only. No project, files, passwords, user commands
        // or host connections. A second expression sees script variables/functions.
        const string script = "$rdValue = 'سلام ''quoted'' $literal'\r\n# comment\n" +
            "$rdHere = @'\r\nfirst\r\nsecond\r\n'@\r\n" +
            "$rdNumber = 1 + `\r\n 2\r\nfunction Get-RdFixtureValue { $rdValue }\n" +
            "$rdAnswer = Read-Host 'fixture-only prompt'\r\n$rdAfter = $rdAnswer + ':after'\n";
        Assert.True(TerminalViewModel.TryPrepareSavedCommand(script, out var line));
        var expected = Convert.ToBase64String(System.Text.Encoding.UTF8.GetBytes("سلام 'quoted' $literal"));
        var verification = "$ErrorActionPreference='Stop'; " + line +
            "; if ($rdNumber -ne 3 -or $rdHere -notmatch 'first\\s+second' -or $rdAfter -ne 'fixture-answer:after' -or " +
            "[System.Convert]::ToBase64String([System.Text.Encoding]::UTF8.GetBytes((Get-RdFixtureValue))) -ne '" +
            expected + "') { exit 19 }; [Console]::WriteLine('RGD_SCOPE_OK')";
        var powershell = Path.Combine(Environment.SystemDirectory, "WindowsPowerShell", "v1.0", "powershell.exe");
        var start = new System.Diagnostics.ProcessStartInfo(powershell)
        {
            UseShellExecute = false, CreateNoWindow = true,
            RedirectStandardOutput = true, RedirectStandardError = true, RedirectStandardInput = true,
            WorkingDirectory = Path.GetTempPath()
        };
        start.ArgumentList.Add("-NoLogo");
        start.ArgumentList.Add("-NoProfile");
        start.ArgumentList.Add("-Command");
        start.ArgumentList.Add(verification);
        using var process = System.Diagnostics.Process.Start(start) ?? throw new InvalidOperationException("Windows PowerShell did not start.");
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(15));
        var output = process.StandardOutput.ReadToEndAsync(timeout.Token);
        var errors = process.StandardError.ReadToEndAsync(timeout.Token);
        try
        {
            // The one synthetic answer is deliberately the only stdin line.
            // If source lines had been pasted as stdin, Read-Host could consume
            // them instead and the independent post-script scope assertion fails.
            await process.StandardInput.WriteLineAsync("fixture-answer").WaitAsync(timeout.Token);
            process.StandardInput.Close();
            await process.WaitForExitAsync(timeout.Token);
        }
        catch (OperationCanceledException)
        {
            if (!process.HasExited) process.Kill(entireProcessTree: true);
            throw;
        }
        Assert.Equal(0, process.ExitCode);
        Assert.Contains("RGD_SCOPE_OK", await output);
        Assert.True(string.IsNullOrWhiteSpace(await errors));
    }

    [Fact]
    public void Shortcut_rejects_control_characters_and_nonmatching_or_relative_directories()
    {
        var repo = Path.Combine(Path.GetTempPath(), "command-project");
        Assert.True(TerminalViewModel.IsSameDirectory(repo, repo + Path.DirectorySeparatorChar));
        Assert.False(TerminalViewModel.IsSameDirectory(repo, repo + "-other"));
        Assert.False(TerminalViewModel.IsSameDirectory(repo, "command-project"));
        Assert.True(TerminalViewModel.IsSafeShortcutLine("php artisan migrate:status"));
        Assert.False(TerminalViewModel.IsSafeShortcutLine("echo x\u001b[0m"));
        Assert.False(TerminalViewModel.IsSafeShortcutLine("echo x\u2028echo y"));
        Assert.False(TerminalViewModel.IsSafeShortcutLine(" "));
    }

    [Fact]
    public async Task Retained_terminal_is_never_the_new_project_tab()
    {
        var session = new FakeTerminalSession { ShortcutPromptToken = "fixture" };
        var prototype = new TerminalViewModel(new FakeTerminalSessionFactory(session));
        await using var workspace = new TerminalTabWorkspace(prototype.CreateSibling);
        var original = Path.Combine(Path.GetTempPath(), "project-original");
        var current = Path.Combine(Path.GetTempPath(), "project-current");
        var tab = workspace.Add(original);
        await tab.Terminal.StartAsync(CancellationToken.None);
        var line = $"PS {original} [RD-fixture:1]> ";
        session.EmitOutput(line);
        Assert.True(tab.Terminal.TryTakeRendererOutput(out _, out _, out var revision));
        Assert.True(tab.Terminal.ObserveRenderedPrompt(revision, line));
        Assert.True(tab.Terminal.CanRunSavedCommand);
        Assert.True(tab.IsForProject(original));
        Assert.False(workspace.Selected!.IsForProject(current));
        Assert.Null(session.LastInput);
    }

    private sealed class FakeTerminalSessionFactory(ITerminalSession session) : ITerminalSessionFactory
    {
        public ITerminalSession Create() => session;
    }

    private sealed class QueueTerminalSessionFactory(params ITerminalSession[] sessions) : ITerminalSessionFactory
    {
        private readonly Queue<ITerminalSession> _sessions = new(sessions);
        public ITerminalSession Create() => _sessions.Dequeue();
    }

    private sealed class FakeTerminalSession : ITerminalSession
    {
        public TerminalSessionState State { get; private set; } = TerminalSessionState.Created;
        public string? StartedWorkingDirectory { get; private set; }
        public string? ShortcutPromptToken { get; init; }
        public string? LastInput { get; private set; }
        public int WriteCount { get; private set; }
        public (int Columns, int Rows)? LastSize { get; private set; }
        public int StopCount { get; private set; }
        public int DisposeCount { get; private set; }
        public Exception? StartException { get; init; }
        public event EventHandler<string>? OutputReceived;
        public event EventHandler<int>? Exited;

        public Task StartAsync(string workingDirectory, CancellationToken cancellationToken)
        {
            if (StartException is not null) throw StartException;
            StartedWorkingDirectory = workingDirectory;
            State = TerminalSessionState.Running;
            return Task.CompletedTask;
        }

        public Task WriteAsync(string input, CancellationToken cancellationToken)
        {
            LastInput = input;
            WriteCount++;
            return Task.CompletedTask;
        }

        public Task ResizeAsync(int columns, int rows, CancellationToken cancellationToken)
        {
            LastSize = (columns, rows);
            return Task.CompletedTask;
        }

        public Task StopAsync(CancellationToken cancellationToken)
        {
            StopCount++;
            State = TerminalSessionState.Exited;
            Exited?.Invoke(this, 0);
            return Task.CompletedTask;
        }

        public void EmitOutput(string text) => OutputReceived?.Invoke(this, text);
        public void EmitExit(int code)
        {
            State = TerminalSessionState.Exited;
            Exited?.Invoke(this, code);
        }

        public ValueTask DisposeAsync() { DisposeCount++; return ValueTask.CompletedTask; }
    }
}

// Licensed under the Apache License 2.0.
// Unit and live ConPTY smoke tests for Roda.TerminalCore (RoyalTerminal MIT managed slice).
#nullable enable

using System;
using System.IO;
using System.IO.Pipes;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Roda.TerminalCore;
using RoyalTerminal.Avalonia.Rendering;
using RoyalTerminal.Terminal;
using Xunit;

namespace Quadrum.Tests;

public sealed class TerminalCoreTests
{
    [Fact]
    public void ANewThemeRecoloursTextThatIsAlreadyThere()
    {
        using var session = new TerminalEngineSession(20, 3, 100, 0xFF111111, 0xFFEEEEEE);
        session.FeedOutputText("a\u001b[38;2;212;160;58mb");

        session.SetDefaultColors(0xFFEEEEEE, 0xFF111111);

        TerminalSnapshotCell[] row = session.CaptureViewport().Cells[0];
        Assert.Equal((0xFFEEEEEEu, 0xFF111111u), (row[0].Foreground, row[0].Background));
        Assert.Equal((0xFFD4A03Au, 0xFF111111u), (row[1].Foreground, row[1].Background));
        Assert.Equal((0xFFEEEEEEu, 0xFF111111u), (row[5].Foreground, row[5].Background));
    }

    [Fact]
    public void SmallWheelMovementsAddUp()
    {
        var w = new WheelSteps();
        Assert.Equal(3, w.Lines(120));
        Assert.Equal(-6, w.Lines(-240));
        Assert.Equal(new[] { 0, 1, 0, 1 }, new[] { w.Lines(20), w.Lines(20), w.Lines(30), w.Lines(10) });
        Assert.Equal(0, w.Lines(30));
        Assert.Equal(-1, w.Lines(-40)); // turning back does not first use up the rest
    }

    [Fact]
    public void AWideCharacterIsMarkedWideSoThatItsWholeBackgroundIsDrawn()
    {
        using var session = new TerminalEngineSession(columns: 10, rows: 2);
        session.FeedOutputText("\u001b[41m\u4e2d\u001b[0mx");

        TerminalSnapshotCell[] row = session.CaptureViewport().Cells[0];
        Assert.True(row[0].IsWide);
        Assert.True(row[1].IsWideContinuation);
        Assert.False(row[2].IsWide);
        Assert.Equal('x', row[2].Codepoint);
    }

    [Fact]
    public void VtProcessor_ParsesTextTrueColorBoldAndOscTitle()
    {
        using var session = new TerminalEngineSession(columns: 40, rows: 10);
        string? observedTitle = null;
        session.TitleChanged += t => observedTitle = t;

        // OSC 0 sets title, SGR 1;38;2;212;160;58m sets bold warm-gold foreground
        session.FeedOutputText("\u001b]0;Roda Shell\u0007\u001b[1;38;2;212;160;58mHello\u001b[0m World");

        TerminalViewportSnapshot snap = session.CaptureViewport();
        Assert.Equal("Roda Shell", observedTitle);
        Assert.Equal("Roda Shell", snap.Title);
        Assert.StartsWith("Hello World", session.GetVisibleText());

        TerminalSnapshotCell h = snap.Cells[0][0];
        Assert.Equal('H', h.Codepoint);
        Assert.True((h.Attributes & CellAttributes.Bold) != 0);
        Assert.Equal(0xFFD4A03Au, h.Foreground);

        TerminalSnapshotCell w = snap.Cells[0][6];
        Assert.Equal('W', w.Codepoint);
        Assert.True((w.Attributes & CellAttributes.Bold) == 0);
    }

    [Fact]
    public void VtProcessor_HandlesAlternateScreenAndBracketedPaste()
    {
        using var session = new TerminalEngineSession(columns: 40, rows: 10);
        session.FeedOutputText("Primary line");
        Assert.False(session.AlternateScreen);
        Assert.False(session.BracketedPaste);

        // Enter alternate screen (DECSET 1049) + enable bracketed paste (DECSET 2004)
        session.FeedOutputText("\u001b[?1049h\u001b[?2004hAlt screen content");
        Assert.True(session.AlternateScreen);
        Assert.True(session.BracketedPaste);
        Assert.Contains("Alt screen content", session.GetVisibleText());

        // Leave alternate screen — primary buffer restored
        session.FeedOutputText("\u001b[?1049l\u001b[?2004l");
        Assert.False(session.AlternateScreen);
        Assert.False(session.BracketedPaste);
        Assert.Contains("Primary line", session.GetVisibleText());
    }

    [Fact]
    public async Task StreamTransport_RoundTripsOutputAndEncodedKeysAndBracketedPaste()
    {
        using var serverToClient = new AnonymousPipeServerStream(PipeDirection.Out);
        using var clientRead = new AnonymousPipeClientStream(PipeDirection.In, serverToClient.GetClientHandleAsString());
        using var clientToServer = new AnonymousPipeServerStream(PipeDirection.In);
        using var clientWrite = new AnonymousPipeClientStream(PipeDirection.Out, clientToServer.GetClientHandleAsString());

        using var session = new TerminalEngineSession(columns: 40, rows: 10);
        var gotOutput = new ManualResetEventSlim(false);
        session.ScreenChanged += () =>
        {
            if (session.GetVisibleText().Contains("READY")) gotOutput.Set();
        };

        await session.StartStreamAsync(clientRead, clientWrite, "PipeTest");

        // Feed READY + enable application cursor keys (DECCKM) + bracketed paste
        byte[] msg = Encoding.UTF8.GetBytes("\u001b[?1h\u001b[?2004hREADY");
        await serverToClient.WriteAsync(msg);
        await serverToClient.FlushAsync();
        Assert.True(gotOutput.Wait(TimeSpan.FromSeconds(3)));

        // Arrow Up in application cursor mode encodes as ESC O A
        Assert.True(session.SendKey("Up"));
        // Ctrl+C encodes as 0x03
        Assert.True(session.SendKey("C", TerminalModifiers.Control, unshiftedCodepoint: 'c'));
        // Bracketed paste wraps text with CSI 200~ ... CSI 201~ and normalizes CRLF -> CR
        session.SendPaste("a\r\nb");
        // Pasted ESC and other control bytes become spaces, so text cannot end the bracketed paste early.
        session.SendPaste("x\u001b[201~rm\ny\u0003z\tw");

        string expected = "\u001bOA\x03\u001b[200~a\rb\u001b[201~" + "\u001b[200~x [201~rm\ry z\tw\u001b[201~";
        byte[] readBuf = new byte[256];
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(3));
        int total = 0;
        while (total < expected.Length)
        {
            int n = await clientToServer.ReadAsync(readBuf.AsMemory(total), cts.Token);
            if (n == 0) break;
            total += n;
        }

        string received = Encoding.UTF8.GetString(readBuf, 0, total);
        Assert.Equal(expected, received);
    }

    [Fact]
    public void StartPty_FailedStartCanBeRetriedOnTheSameSession()
    {
        if (!OperatingSystem.IsWindows()) return;

        using var session = new TerminalEngineSession(columns: 80, rows: 24);
        Assert.ThrowsAny<Exception>(() => session.StartPty(new TerminalLaunchSpec(
            DisplayName: "Missing",
            Executable: "roda-no-such-program.exe",
            Arguments: Array.Empty<string>())));

        var exited = new ManualResetEventSlim(false);
        session.ProcessExited += _ => exited.Set();
        session.StartPty(new TerminalLaunchSpec(
            DisplayName: "Retry",
            Executable: "cmd.exe",
            Arguments: new[] { "/c", "exit 0" }));
        Assert.True(exited.Wait(TimeSpan.FromSeconds(10)), "Expected the retried child process to start and exit.");
    }

    [Fact]
    public void CommandBuilder_BuildsStruoPresetsAndQuadrumSshWslSafely()
    {
        TerminalLaunchSpec claude = TerminalCommandBuilder.ForStruoPreset(
            StruoTerminalPreset.ClaudeCode,
            commandExists: cmd => cmd == "claude.cmd");
        Assert.Equal("claude.cmd", claude.Executable);
        Assert.Empty(claude.Arguments);

        TerminalLaunchSpec agy = TerminalCommandBuilder.ForStruoPreset(
            StruoTerminalPreset.AntigravityCli,
            commandExists: cmd => cmd == "agy.exe");
        Assert.Equal("agy.exe", agy.Executable);

        TerminalLaunchSpec ssh = TerminalCommandBuilder.ForSsh(
            host: "10.0.0.5",
            port: 2222,
            username: "admin",
            jumpHost: "bastion.lan");
        Assert.Equal("ssh.exe", ssh.Executable);
        Assert.Equal(new[] { "-p", "2222", "-J", "bastion.lan", "admin@10.0.0.5" }, ssh.Arguments);

        TerminalLaunchSpec sshDefaultPort = TerminalCommandBuilder.ForSsh(host: "server.lan");
        Assert.Equal(new[] { "server.lan" }, sshDefaultPort.Arguments);

        TerminalLaunchSpec wsl = TerminalCommandBuilder.ForWsl(
            distribution: "Ubuntu",
            username: "dev",
            workingDirectory: "/home/dev");
        Assert.Equal("wsl.exe", wsl.Executable);
        Assert.Equal(new[] { "-d", "Ubuntu", "-u", "dev", "--cd", "/home/dev" }, wsl.Arguments);
    }

    [Fact]
    public void WindowsConPty_RunsRealChildProcessAndCapturesOutput()
    {
        if (!OperatingSystem.IsWindows()) return;

        using var session = new TerminalEngineSession(columns: 80, rows: 24);
        var sawMarker = new ManualResetEventSlim(false);
        var exited = new ManualResetEventSlim(false);
        session.ScreenChanged += () =>
        {
            if (session.GetVisibleText().Contains("RODA_PTY_OK")) sawMarker.Set();
        };
        session.ProcessExited += _ => exited.Set();

        session.StartPty(new TerminalLaunchSpec(
            DisplayName: "ConPTY Smoke",
            Executable: "cmd.exe",
            Arguments: new[] { "/c", "echo RODA_PTY_OK" }));

        Assert.True(sawMarker.Wait(TimeSpan.FromSeconds(10)), "Expected ConPTY child output 'RODA_PTY_OK'.");
        Assert.True(exited.Wait(TimeSpan.FromSeconds(10)), "Expected ConPTY child process to exit.");
    }
}

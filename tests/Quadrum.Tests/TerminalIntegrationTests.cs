// Spoke-Quadrum. Licensed under the Apache License 2.0.
// Tests for embedded SSH / WSL terminal launch parsing and Roda.TerminalCore integration.

using System.IO;
using Quadrum.Core;
using Roda.TerminalCore;
using RoyalTerminal.Avalonia.Rendering;
using RoyalTerminal.Terminal;
using Xunit;

namespace Quadrum.Tests;

public sealed class TerminalIntegrationTests
{
    [Fact]
    public void SessionLaunchParser_ParsesSshWithJumpHostAndDefaultPort()
    {
        var (opts, err) = SessionLaunchParser.Parse(new[]
        {
            "--protocol", "ssh",
            "--host", "10.0.0.15",
            "--user", "ops",
            "--ssh-jump", "bastion.lan",
            "--title", "Build box",
        });

        Assert.Null(err);
        Assert.NotNull(opts);
        Assert.Equal(SessionProtocol.Ssh, opts!.ParsedProtocol);
        Assert.Equal("10.0.0.15", opts.Host);
        Assert.Equal(22, opts.Port);
        Assert.Equal("ops", opts.Username);
        Assert.Equal("bastion.lan", opts.SshJumpHost);
        Assert.Equal("Build box", opts.DisplayTitle);

        TerminalLaunchSpec spec = TerminalCommandBuilder.ForSsh(
            opts.Host, opts.Port, opts.Username, opts.SshJumpHost, opts.Title);
        Assert.Equal("ssh.exe", spec.Executable);
        Assert.Equal(new[] { "-J", "bastion.lan", "ops@10.0.0.15" }, spec.Arguments);
    }

    [Fact]
    public void SessionLaunchParser_ParsesWslWithoutHostRequirement()
    {
        var (opts, err) = SessionLaunchParser.Parse(new[]
        {
            "--protocol", "wsl",
            "--wsl-distro", "Ubuntu-24.04",
            "--user", "dev",
            "--workdir", "/home/dev/work",
        });

        Assert.Null(err);
        Assert.NotNull(opts);
        Assert.Equal(SessionProtocol.Wsl, opts!.ParsedProtocol);
        Assert.Equal("Ubuntu-24.04", opts.WslDistro);
        Assert.Equal("dev", opts.Username);
        Assert.Equal("/home/dev/work", opts.WorkingDirectory);

        TerminalLaunchSpec spec = TerminalCommandBuilder.ForWsl(
            opts.WslDistro, opts.Username, opts.WorkingDirectory);
        Assert.Equal("wsl.exe", spec.Executable);
        Assert.Equal(new[] { "-d", "Ubuntu-24.04", "-u", "dev", "--cd", "/home/dev/work" }, spec.Arguments);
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
    public async Task SendPaste_CannotBeEndedByThePastedText()
    {
        using var sent = new MemoryStream();
        using var session = new TerminalEngineSession(columns: 60, rows: 12);
        await session.StartStreamAsync(new System.IO.Pipelines.Pipe().Reader.AsStream(), sent, "Paste");
        session.FeedOutputText("\u001b[?2004h");

        session.SendPaste("a\u001b[201~\r\nb");

        Assert.Equal("\u001b[200~a [201~\rb\u001b[201~", System.Text.Encoding.UTF8.GetString(sent.ToArray()));
    }

    [Fact]
    public void TerminalEngineSession_RendersVtAndRunsLiveConPty()
    {
        using var vt = new TerminalEngineSession(columns: 60, rows: 12);
        vt.FeedOutputText("\u001b]0;Quadrum SSH\u0007\u001b[1;32mConnected\u001b[0m");
        TerminalViewportSnapshot snap = vt.CaptureViewport();
        Assert.Equal("Quadrum SSH", snap.Title);
        Assert.Contains("Connected", vt.GetVisibleText());
        Assert.True((snap.Cells[0][0].Attributes & CellAttributes.Bold) != 0);

        if (!OperatingSystem.IsWindows()) return;

        using var pty = new TerminalEngineSession(columns: 80, rows: 24);
        var saw = new ManualResetEventSlim(false);
        var exited = new ManualResetEventSlim(false);
        pty.ScreenChanged += () =>
        {
            if (pty.GetVisibleText().Contains("QUADRUM_PTY_OK")) saw.Set();
        };
        pty.ProcessExited += _ => exited.Set();

        pty.StartPty(new TerminalLaunchSpec(
            DisplayName: "Quadrum PTY Smoke",
            Executable: "cmd.exe",
            Arguments: new[] { "/c", "echo QUADRUM_PTY_OK" }));

        Assert.True(saw.Wait(TimeSpan.FromSeconds(10)));
        Assert.True(exited.Wait(TimeSpan.FromSeconds(10)));
    }
}

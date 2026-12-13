using Quadrum.Core;
using Xunit;

namespace Quadrum.Tests;

public sealed class CoreLogicTests
{
    [Fact]
    public void SessionLaunchParser_ParsesVncCliArgs()
    {
        var (opts, err) = SessionLaunchParser.Parse([
            "--protocol", "vnc",
            "--host", "10.0.0.5",
            "--port", "5902",
            "--title", "Home Lab",
            "--machine-id", "remote:abc",
            "--theme", "dark",
            "--scale", "actual",
            "--fullscreen",
            "--single-app",
            "--machine-badge", "Office PC",
        ]);

        Assert.Null(err);
        Assert.NotNull(opts);
        Assert.Equal(SessionProtocol.Vnc, opts.ParsedProtocol);
        Assert.Equal("10.0.0.5", opts.Host);
        Assert.Equal(5902, opts.Port);
        Assert.Equal("Home Lab", opts.DisplayTitle);
        Assert.Equal(ViewerTheme.Dark, opts.ParsedTheme);
        Assert.Equal(ViewerScaleMode.Actual, opts.ParsedScale);
        Assert.True(opts.FullScreen);
        Assert.True(opts.SingleApp);
        Assert.Equal("Office PC", opts.MachineBadge);
        Assert.Equal("Roda.Quadrum.remoteabc", opts.EffectiveAppUserModelId);
    }

    [Fact]
    public void SessionLaunchParser_LoadsSessionFileAndAppliesCliOverride()
    {
        var saved = new SessionLaunchOptions
        {
            Protocol = "vnc",
            Host = "127.0.0.1",
            Port = 5911,
            Title = "Ubuntu VM",
            MachineId = "qemu:u24",
            Theme = "metal-light",
        };
        string json = SessionLaunchParser.Serialize(saved);

        var (opts, err) = SessionLaunchParser.Parse(
            ["--session-file", "ignored.json", "--theme", "dark"],
            _ => json);

        Assert.Null(err);
        Assert.NotNull(opts);
        Assert.Equal("127.0.0.1", opts.Host);
        Assert.Equal(5911, opts.Port);
        Assert.Equal("Ubuntu VM", opts.DisplayTitle);
        Assert.Equal(ViewerTheme.Dark, opts.ParsedTheme);
    }

    [Fact]
    public void SessionLaunchParser_RejectsBadPort()
    {
        var (opts, err) = SessionLaunchParser.Parse(["--protocol", "vnc", "--host", "127.0.0.1", "--port", "99999"]);
        Assert.Null(opts);
        Assert.NotNull(err);
    }

    [Fact]
    public void ReconnectPolicy_RetriesWithinTwoMinuteWindowThenTimesOut()
    {
        var policy = new ReconnectPolicy(TimeSpan.FromMinutes(2));
        var t0 = new DateTimeOffset(2026, 12, 13, 12, 0, 0, TimeSpan.Zero);

        var d1 = policy.NextDelay(t0);
        Assert.Equal(TimeSpan.FromSeconds(2), d1);
        Assert.Equal(ReconnectPhase.Reconnecting, policy.Phase);
        Assert.Contains("try 1", policy.BannerText("Home Lab"));

        var d2 = policy.NextDelay(t0.AddSeconds(10));
        Assert.Equal(TimeSpan.FromSeconds(3), d2);
        Assert.Contains("try 2", policy.BannerText("Home Lab"));

        // At 1m58s elapsed, remaining window is 2s (< 5s backoff) -> clamped to 2s
        var d3 = policy.NextDelay(t0.AddSeconds(118));
        Assert.Equal(TimeSpan.FromSeconds(2), d3);

        // At 2m00s elapsed -> timed out
        var d4 = policy.NextDelay(t0.AddMinutes(2));
        Assert.Null(d4);
        Assert.Equal(ReconnectPhase.TimedOut, policy.Phase);
    }

    [Fact]
    public void ReconnectPolicy_StopByUserPreventsFurtherRetries()
    {
        var policy = new ReconnectPolicy();
        var t0 = DateTimeOffset.UtcNow;
        Assert.NotNull(policy.NextDelay(t0));
        policy.StopByUser();
        Assert.Null(policy.NextDelay(t0.AddSeconds(5)));
        Assert.Equal(ReconnectPhase.StoppedByUser, policy.Phase);
    }

    [Fact]
    public void DisplayMath_FitAndMapCoordinates()
    {
        var rect = DisplayMath.ComputeImageRect(1000, 500, 1920, 1080, ViewerScaleMode.Fit);
        Assert.Equal(500.0, rect.Height, 1);
        Assert.InRange(rect.Width, 888, 890);

        var (rx, ry) = DisplayMath.MapToRemotePixel(rect.X + rect.Width / 2, rect.Y + rect.Height / 2, rect, 1920, 1080);
        Assert.InRange(rx, 959, 961);
        Assert.InRange(ry, 539, 541);
    }

    [Fact]
    public void DisplayMath_AlignsEvenDimensions()
    {
        var (w, h) = DisplayMath.AlignEvenVideoSize(2561, 1441, maxLongEdge: 1280);
        Assert.Equal(0, w % 2);
        Assert.Equal(0, h % 2);
        Assert.True(w <= 1280 && h <= 1280);
    }

    [Fact]
    public void ExitCodes_AlertRuleMatchesCard2560A()
    {
        Assert.False(QuadrumExitCodes.ShouldAlertReconnect(QuadrumExitCodes.NormalClose));
        Assert.True(QuadrumExitCodes.ShouldAlertReconnect(QuadrumExitCodes.ConnectionLost));
        Assert.True(QuadrumExitCodes.ShouldAlertReconnect(QuadrumExitCodes.ConnectFailed));
    }
}

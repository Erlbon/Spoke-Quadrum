using System.IO;
using Quadrum.Core;
using Quadrum.Service;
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
    public void DisplayMath_ScalesAPictureClickToTheRealScreen()
    {
        Assert.Equal(3839, DisplayMath.ScalePixel(1919, fromSize: 1920, toSize: 3840));
        Assert.Equal(0, DisplayMath.ScalePixel(0, 1920, 3840));
        Assert.Equal(700, DisplayMath.ScalePixel(700, fromSize: 0, toSize: 3840)); // an older viewer sends no size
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

    [Fact]
    public void SessionLaunchParser_ParsesRdpAndQuadrumDefaultsAndRunModes()
    {
        Assert.Equal(QuadrumRunMode.About, SessionLaunchParser.Parse([]).Options?.RunMode); // a double click on Quadrum.exe

        var (rdp, rdpErr) = SessionLaunchParser.Parse(["--protocol", "rdp", "--host", "192.168.1.40", "--user", "alex"]);
        Assert.Null(rdpErr);
        Assert.NotNull(rdp);
        Assert.Equal(SessionProtocol.Rdp, rdp.ParsedProtocol);
        Assert.Equal(3389, rdp.Port);
        Assert.Equal("alex", rdp.Username);

        // 2562A defaults: clipboard and audio playback ON, sensitive devices OFF
        Assert.True(rdp.Devices.Clipboard);
        Assert.True(rdp.Devices.AudioPlayback);
        Assert.False(rdp.Devices.Microphone);
        Assert.False(rdp.Devices.Camera);
        Assert.False(rdp.Devices.Printers);
        Assert.False(rdp.Devices.SmartCards);
        Assert.False(rdp.Devices.Usb);
        Assert.Empty(rdp.Devices.Drives);

        var (q, qErr) = SessionLaunchParser.Parse(["--protocol", "quadrum", "--host", "100.64.0.9", "--window-id", "42"]);
        Assert.Null(qErr);
        Assert.NotNull(q);
        Assert.Equal(SessionProtocol.Quadrum, q.ParsedProtocol);
        Assert.Equal(39481, q.Port);
        Assert.Equal(42u, q.RemoteWindowId);

        var (hostMode, hostErr) = SessionLaunchParser.Parse(["--host-mode"]);
        Assert.Null(hostErr);
        Assert.NotNull(hostMode);
        Assert.Equal(QuadrumRunMode.Host, hostMode.RunMode);
        Assert.Equal(39481, hostMode.Port);

        var (svc, svcErr) = SessionLaunchParser.Parse(["--service"]);
        Assert.Null(svcErr);
        Assert.Equal(QuadrumRunMode.Service, svc!.RunMode);

        // The service's host has no port of its own here, so that HostPort in host-config.json counts
        var (worker, _) = SessionLaunchParser.Parse(["--service-host", "--service-events", "x"]);
        Assert.Equal(0, worker!.Port);
        var (workerWithPort, _) = SessionLaunchParser.Parse(["--service-host", "--port", "40000"]);
        Assert.Equal(40000, workerWithPort!.Port);

        // The same for the installation: without --port, the port in the file stays
        Assert.Equal(0, SessionLaunchParser.Parse(["--install-service"]).Options!.Port);
        Assert.Equal(40000, SessionLaunchParser.Parse(["--install-service", "--port", "40000"]).Options!.Port);
    }

    [Fact]
    public void SessionLaunchParser_RoundTripsDeviceRedirectionInSessionFile()
    {
        var saved = new SessionLaunchOptions
        {
            Protocol = "rdp",
            Host = "office.local",
            Port = 3390,
            Username = "alex",
            Devices = new DeviceRedirectionOptions
            {
                Clipboard = false,
                AudioPlayback = true,
                Microphone = true,
                Printers = true,
                Drives = ["C:", "D:"],
            },
        };
        string json = SessionLaunchParser.Serialize(saved);
        var (loaded, err) = SessionLaunchParser.Parse(["--session-file", "test.json"], _ => json);

        Assert.Null(err);
        Assert.NotNull(loaded);
        Assert.Equal(SessionProtocol.Rdp, loaded.ParsedProtocol);
        Assert.Equal(3390, loaded.Port);
        Assert.Equal("alex", loaded.Username);
        Assert.False(loaded.Devices.Clipboard);
        Assert.True(loaded.Devices.Microphone);
        Assert.True(loaded.Devices.Printers);
        Assert.Equal(["C:", "D:"], loaded.Devices.Drives);
    }

    [Fact]
    public void ScreenSelectionOptions_ComputesMultiMonitorSpanBounds()
    {
        MonitorRect[] monitors =
        [
            new MonitorRect(0, -1920, 0, 1920, 1080, IsPrimary: false),
            new MonitorRect(1, 0, 0, 2560, 1440, IsPrimary: true),
            new MonitorRect(2, 2560, 0, 1920, 1080, IsPrimary: false),
        ];

        Assert.Null(ScreenSelectionOptions.ComputeSpanBounds(monitors, new ScreenSelectionOptions { Mode = "this" }));

        var all = ScreenSelectionOptions.ComputeSpanBounds(monitors, new ScreenSelectionOptions { Mode = "all" });
        Assert.NotNull(all);
        Assert.Equal(-1920, all.Value.Left);
        Assert.Equal(0, all.Value.Top);
        Assert.Equal(6400, all.Value.Width);
        Assert.Equal(1440, all.Value.Height);

        var sel = new ScreenSelectionOptions { Mode = "selected", MonitorIndices = [2, 1] };
        var picked = ScreenSelectionOptions.ComputeSpanBounds(monitors, sel);
        Assert.NotNull(picked);
        Assert.Equal(0, picked.Value.Left);
        Assert.Equal(4480, picked.Value.Width);
        Assert.Equal("1,2", sel.FormatSelectedMonitorsCsv());
    }

    [Fact]
    public void SessionLaunchParser_ParsesScreensGatewayAndWebPort()
    {
        var (opts, err) = SessionLaunchParser.Parse([
            "--protocol", "rdp",
            "--host", "work.internal",
            "--screens", "0,2",
            "--rd-gateway", "gw.company.example",
            "--rd-gateway-user", "alex",
        ]);
        Assert.Null(err);
        Assert.NotNull(opts);
        Assert.Equal(ScreenSelectionMode.SelectedScreens, opts.Screens.ParsedMode);
        Assert.Equal([0, 2], opts.Screens.MonitorIndices);
        Assert.NotNull(opts.Gateway);
        Assert.True(opts.Gateway.IsRdGateway);
        Assert.Equal("gw.company.example", opts.Gateway.Host);
        Assert.Equal("alex", opts.Gateway.User);

        var (host, hostErr) = SessionLaunchParser.Parse(["--host-mode", "--web-port", "39482"]);
        Assert.Null(hostErr);
        Assert.Equal(39482, host!.WebPort);
    }

    [Fact]
    public void DeviceRedirectionOptions_MatchesPickedDrivesIndividually()
    {
        string[] selected = ["c", "D:\\", "e:"];

        Assert.Equal('C', DeviceRedirectionOptions.NormalizeDriveLetter("c"));
        Assert.Equal('D', DeviceRedirectionOptions.NormalizeDriveLetter("D:\\"));
        Assert.Equal('C', DeviceRedirectionOptions.NormalizeDriveLetter("Local Disk (C:)"));
        Assert.Equal('E', DeviceRedirectionOptions.NormalizeDriveLetter("E: (Data)"));
        Assert.Null(DeviceRedirectionOptions.NormalizeDriveLetter(""));
        Assert.Null(DeviceRedirectionOptions.NormalizeDriveLetter("Network Share"));

        Assert.True(DeviceRedirectionOptions.MatchesDrive("Local Disk (C:)", selected));
        Assert.True(DeviceRedirectionOptions.MatchesDrive("D:", selected));
        Assert.True(DeviceRedirectionOptions.MatchesDrive("Data (e:)", selected));
        Assert.True(DeviceRedirectionOptions.MatchesDrive("C:\\\0", selected)); // as the RDP control names it
        Assert.False(DeviceRedirectionOptions.MatchesDrive("Local Disk (F:)", selected));
        Assert.False(DeviceRedirectionOptions.MatchesDrive("C:", []));
    }

    [Fact]
    public void DisplayMath_ComputesMsRdpedispPhysicalMm()
    {
        // 1920x1080 @ 100% -> ~508x286 mm
        var s100 = DisplayMath.ComputeRdpDisplaySettings(1921, 1080, 100);
        Assert.Equal(1920u, s100.WidthPx); // even width
        Assert.Equal(1080u, s100.HeightPx);
        Assert.Equal(100u, s100.DesktopScalePercent);
        Assert.InRange(s100.PhysicalWidthMm, 505u, 511u);
        Assert.InRange(s100.PhysicalHeightMm, 283u, 289u);

        var s150 = DisplayMath.ComputeRdpDisplaySettings(2560, 1440, 150);
        Assert.Equal(150u, s150.DesktopScalePercent);
        Assert.InRange(s150.PhysicalWidthMm, 448u, 456u);

        // 200% desktop scale: small height clamped to >= 200 mm
        var s200 = DisplayMath.ComputeRdpDisplaySettings(3840, 2160, 200);
        Assert.Equal(200u, s200.DesktopScalePercent);
        Assert.InRange(s200.PhysicalWidthMm, 505u, 511u);
        Assert.True(s200.PhysicalHeightMm >= 200u && s200.PhysicalHeightMm <= 10000u);
    }

    [Fact]
    public void FullscreenKeyInterceptLogic_ReleasesOnCtrlAltHomeAndForwardsShellShortcuts()
    {
        var logic = new FullscreenKeyInterceptLogic();

        // captureSystemKeys: false: the Win key passes through,
        // but Ctrl+Alt+Home is always caught to hand keys & bars back to Roda (2564A).
        Assert.Equal(FullscreenHookAction.PassThrough, logic.ProcessKey(FullscreenKeyInterceptLogic.VkLWin, isUp: false, captureSystemKeys: false));
        Assert.Equal(FullscreenHookAction.PassThrough, logic.ProcessKey(FullscreenKeyInterceptLogic.VkLWin, isUp: true, captureSystemKeys: false));
        Assert.Equal(FullscreenHookAction.PassThrough, logic.ProcessKey(FullscreenKeyInterceptLogic.VkLControl, isUp: false, captureSystemKeys: false));
        Assert.Equal(FullscreenHookAction.PassThrough, logic.ProcessKey(FullscreenKeyInterceptLogic.VkLMenu, isUp: false, captureSystemKeys: false));
        Assert.Equal(FullscreenHookAction.ReleaseToRoda, logic.ProcessKey(FullscreenKeyInterceptLogic.VkHome, isUp: false, captureSystemKeys: false));
        Assert.Empty(logic.ResetAndDrainForwardedKeys());

        // RDP, VNC and Quadrum Peer (captureSystemKeys: true): Win+D and Alt+Tab forward remotely; Win+L stays local.
        Assert.Equal(FullscreenHookAction.ForwardToRemote, logic.ProcessKey(FullscreenKeyInterceptLogic.VkLWin, isUp: false, captureSystemKeys: true));
        Assert.Equal(FullscreenHookAction.ForwardToRemote, logic.ProcessKey(0x44 /* D */, isUp: false, captureSystemKeys: true));
        Assert.Equal(FullscreenHookAction.PassThrough, logic.ProcessKey(FullscreenKeyInterceptLogic.VkL, isUp: false, captureSystemKeys: true));
        Assert.Equal(FullscreenHookAction.ForwardToRemote, logic.ProcessKey(0x44 /* D */, isUp: true, captureSystemKeys: true));
        Assert.Equal(FullscreenHookAction.ForwardToRemote, logic.ProcessKey(FullscreenKeyInterceptLogic.VkLWin, isUp: true, captureSystemKeys: true));

        // The bar comes out while Win is held: its release still reaches the other PC.
        Assert.Equal(FullscreenHookAction.ForwardToRemote, logic.ProcessKey(FullscreenKeyInterceptLogic.VkLWin, isUp: false, captureSystemKeys: true));
        Assert.Equal(FullscreenHookAction.ForwardToRemote, logic.ProcessKey(FullscreenKeyInterceptLogic.VkLWin, isUp: true, captureSystemKeys: false));

        // Alt+Tab forwards Tab while Alt is held; normal keys pass through; draining releases held keys.
        Assert.Equal(FullscreenHookAction.PassThrough, logic.ProcessKey(0x41 /* A */, isUp: false, captureSystemKeys: true));
        Assert.Equal(FullscreenHookAction.PassThrough, logic.ProcessKey(FullscreenKeyInterceptLogic.VkLMenu, isUp: false, captureSystemKeys: true));
        Assert.Equal(FullscreenHookAction.ForwardToRemote, logic.ProcessKey(FullscreenKeyInterceptLogic.VkTab, isUp: false, captureSystemKeys: true));
        uint[] drained = logic.ResetAndDrainForwardedKeys();
        Assert.Equal([FullscreenKeyInterceptLogic.VkTab], drained);
    }

    [Fact]
    public void ANewPortKeepsThePin()
    {
        string dir = Directory.CreateTempSubdirectory("quadrum-tests-").FullName;
        try
        {
            string path = Path.Combine(dir, "host-config.json");
            Assert.True(QuadrumHostConfigStore.SetPort(path, 40000)); // no file yet
            QuadrumHostConfigStore.Save(path, new QuadrumHostConfig { HostPin = "my own pin", HostPort = 40000 });

            Assert.False(QuadrumHostConfigStore.SetPort(path, 40000));
            Assert.True(QuadrumHostConfigStore.SetPort(path, 40001));

            var cfg = QuadrumHostConfigStore.LoadOrCreate(path);
            Assert.Equal(40001, cfg.HostPort);
            Assert.Equal("my own pin", cfg.HostPin);

            using (new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.None))
                Assert.ThrowsAny<IOException>(() => QuadrumHostConfigStore.SetPort(path, 40002));
            Assert.Equal("my own pin", QuadrumHostConfigStore.LoadOrCreate(path).HostPin);
        }
        finally
        {
            Directory.Delete(dir, true);
        }
    }

    [Fact]
    public void ADamagedHostConfigIsKeptBesideTheNewOne()
    {
        string dir = Directory.CreateTempSubdirectory("quadrum-tests-").FullName;
        try
        {
            string path = Path.Combine(dir, "host-config.json");
            const string damaged = """{ "HostPort": 39491 "HostPin": "my-own-pin-123" }""";
            File.WriteAllText(path, damaged);

            var made = QuadrumHostConfigStore.LoadOrCreate(path);

            Assert.Equal(damaged, File.ReadAllText(path + ".bad"));
            Assert.Equal(made.HostPin, QuadrumHostConfigStore.LoadOrCreate(path).HostPin);
        }
        finally
        {
            Directory.Delete(dir, true);
        }
    }

    [Theory]
    [InlineData(2308, true)]  // socket closed: the drop seen in Roda's test on 14 Dec 2026
    [InlineData(264, true)]   // timed out
    [InlineData(0, false)]    // sign-in refused or cancelled: retrying would lock the account
    public void RdpRetriesOnlyNetworkDrops(int reason, bool retry) =>
        Assert.Equal(retry, RdpDisconnect.IsNetworkDrop(reason));

    [Theory]
    [InlineData("CredSSP authentication failed.", true)]
    [InlineData("The server closed the connection.", false)] // a saved password must survive a drop
    public void OnlyARefusedSignInForgetsTheSavedPassword(string description, bool refused) =>
        Assert.Equal(refused, RdpDisconnect.IsRefusedSignIn(description));

    [Theory]
    [InlineData(12, true)]  // the user signed out over there
    [InlineData(2, true)]   // a program there signed the session out
    [InlineData(0, false)]  // no more said: the server cut the session
    [InlineData(5, false)]  // someone else connected
    public void RdpSignOutIsToldApartFromACut(int extended, bool signOut) =>
        Assert.Equal(signOut, RdpDisconnect.IsSignOut(extended));
}

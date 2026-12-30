using System.IO;
using System.Net;
using System.Net.Security;
using Quadrum.Core.Protocol;
using Quadrum.Host;
using Quadrum.Media;
using Quadrum.Peer;
using Xunit;

namespace Quadrum.Tests;

/// <summary>
/// Full TLS 1.3 end-to-end integration test of QuadrumHostServer <-> QuadrumPeerClient:
/// verifies a refusal, 2566A changed-certificate rejection, ListWindowsAsync, and live
/// Media Foundation H.264 video streaming decoded through VideoDisplayRenderer.
/// </summary>
public sealed class LiveQuadrumLoopbackTests
{
    private static bool PaintSyntheticFrame(int frameIndex, int w, int h, byte[] bgra)
    {
        int stride = w * 4;
        for (int y = 0; y < h; y++)
        {
            for (int x = 0; x < w; x++)
            {
                int idx = y * stride + x * 4;
                bgra[idx + 0] = (byte)((x + frameIndex * 19) & 0xFF);
                bgra[idx + 1] = (byte)((y + frameIndex * 11) & 0xFF);
                bgra[idx + 2] = (byte)(80 + ((x + y) & 0x7F));
                bgra[idx + 3] = 255;
            }
        }
        return true;
    }

    [Fact]
    public async Task Client_GivesUpOnAHostThatNeverAnswers()
    {
        var silent = new System.Net.Sockets.TcpListener(IPAddress.Loopback, 0);
        silent.Start();
        try
        {
            using var renderer = new VideoDisplayRenderer(dispatcher: null);
            using var client = new QuadrumPeerClient(new TrustedHostStore(Path.GetTempPath()), renderer);
            var connecting = client.ConnectAsync(
                "127.0.0.1", ((IPEndPoint)silent.LocalEndpoint).Port, _ => false, () => null);
            await Assert.ThrowsAsync<TimeoutException>(() => connecting.WaitAsync(TimeSpan.FromSeconds(20)));
        }
        finally { silent.Stop(); }
    }

    /// <summary>The host here only listens: the real one would type on this PC.</summary>
    [Fact]
    public async Task Client_ReleasesOnlyTheKeysStillHeld()
    {
        var dir = Directory.CreateTempSubdirectory("quadrum-test-keys-");
        var listener = new System.Net.Sockets.TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        try
        {
            var keys = Task.Run(async () =>
            {
                using var certificate = QuadrumTlsIdentity.LoadOrCreateHostCertificate(dir.FullName);
                using var tcp = await listener.AcceptTcpClientAsync();
                using var ssl = new SslStream(tcp.GetStream());
                using var writeLock = new SemaphoreSlim(1, 1);
                await ssl.AuthenticateAsServerAsync(certificate);
                await QuadrumFraming.WriteControlAsync(ssl, writeLock, new ControlMessage { Type = "challenge", Nonce = "00" }, default);
                await QuadrumFraming.ReadFrameAsync(ssl, default);
                await QuadrumFraming.WriteControlAsync(ssl, writeLock, new ControlMessage { Type = "auth_ack", Accepted = true }, default);

                var seen = new List<(ushort Key, bool Down)>();
                while (true)
                {
                    var frame = await QuadrumFraming.ReadFrameAsync(ssl, default);
                    var msg = QuadrumFraming.DecodeControl(frame!.Value.Payload)!;
                    if (msg.Type == "text") return seen;
                    if (msg.Type == "key") seen.Add((msg.VirtualKey, msg.IsDown));
                }
            });

            using var renderer = new VideoDisplayRenderer(dispatcher: null);
            using var client = new QuadrumPeerClient(new TrustedHostStore(dir.FullName), renderer);
            var (ok, err, _) = await client.ConnectAsync(
                "127.0.0.1", ((IPEndPoint)listener.LocalEndpoint).Port, _ => true, () => "made-up");
            Assert.True(ok, err);

            client.SendKey(0x41, true);
            client.SendKey(0x41, false);
            client.SendKey(0x12, true);
            client.ReleaseKeys();
            client.ReleaseKeys();
            client.SendText("end");

            Assert.Equal([(0x41, true), (0x41, false), (0x12, true), (0x12, false)], await keys.WaitAsync(TimeSpan.FromSeconds(10)));
        }
        finally
        {
            listener.Stop();
            dir.Delete(recursive: true);
        }
    }

    [Fact]
    public async Task Client_IsToldThatAWindowHostCannotSendCtrlAltDel()
    {
        var dir = Directory.CreateTempSubdirectory("quadrum-test-sas-");
        try
        {
            using var server = new QuadrumHostServer(IPAddress.Loopback, port: 0, configDir: dir.FullName);
            server.Access.Ask = (_, _) => Task.FromResult(VisitorAccess.Control);
            server.Start();
            using var renderer = new VideoDisplayRenderer(dispatcher: null);
            using var client = new QuadrumPeerClient(new TrustedHostStore(Path.Combine(dir.FullName, "client")), renderer);
            var refused = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
            client.ShortcutRefused += reason => refused.TrySetResult(reason);
            var (ok, err, _) = await client.ConnectAsync("127.0.0.1", server.BoundPort, _ => true, () => "made-up");
            Assert.True(ok, err);

            client.SendShortcut(Quadrum.Core.RemoteShortcut.CtrlAltDel);
            Assert.Contains("Ctrl+Alt+Del", await refused.Task.WaitAsync(TimeSpan.FromSeconds(10)));
        }
        finally
        {
            dir.Delete(recursive: true);
        }
    }

    [Fact]
    public async Task QuadrumHostAndClient_EnforcesTrustAndRefusalAndStreamsLiveH264OverTls13()
    {
        string hostDir = Path.Combine(Path.GetTempPath(), "quadrum-host-" + Guid.NewGuid().ToString("N"));
        string clientDir = Path.Combine(Path.GetTempPath(), "quadrum-client-" + Guid.NewGuid().ToString("N"));

        try
        {
            using var server = new QuadrumHostServer(
                IPAddress.Loopback,
                port: 0,
                configDir: hostDir,
                hostName: "Lab-Box",
                syntheticFrameGenerator: PaintSyntheticFrame);
            server.Access.Ask = (_, _) => Task.FromResult(VisitorAccess.Refused);
            server.Start();
            Assert.True(server.BoundPort > 0);

            var trustStore = new TrustedHostStore(clientDir);

            // 1. Pre-seed a mismatched fingerprint -> 2566A must present CertTrustStatus.Changed and abort when rejected
            string hostKey = TrustedHostStore.MakeHostKey("127.0.0.1", server.BoundPort);
            trustStore.Trust(hostKey, "00:00:00:00", "CN=OldHost", "CN=OldHost");

            using (var renderer = new VideoDisplayRenderer(dispatcher: null))
            using (var client = new QuadrumPeerClient(trustStore, renderer))
            {
                CertTrustStatus? seenStatus = null;
                var (ok, err, canRetry) = await client.ConnectAsync(
                    "127.0.0.1",
                    server.BoundPort,
                    approveCertificate: check =>
                    {
                        seenStatus = check.Status;
                        return false; // User declines changed certificate
                    },
                    promptPin: () => null);

                Assert.False(ok);
                Assert.False(canRetry);
                Assert.Equal(CertTrustStatus.Changed, seenStatus);
                Assert.Contains("certificate", err ?? "", StringComparison.OrdinalIgnoreCase);
            }

            // 2. Approve new cert, and the person at the host refuses
            using (var renderer = new VideoDisplayRenderer(dispatcher: null))
            using (var client = new QuadrumPeerClient(trustStore, renderer))
            {
                var (ok, err, canRetry) = await client.ConnectAsync(
                    "127.0.0.1",
                    server.BoundPort,
                    approveCertificate: _ => true,
                    promptPin: () => null);

                Assert.False(ok);
                Assert.False(canRetry);
                Assert.Contains("let you in", err ?? "", StringComparison.OrdinalIgnoreCase);
            }

            // 3. Cert is now trusted (no callback needed), the person lets them in, ListWindows & live H.264 stream decode cleanly
            server.Access.Ask = (_, _) => Task.FromResult(VisitorAccess.Control);
            using var decodedThree = new ManualResetEventSlim(false);
            int decodedW = 0;
            int decodedH = 0;
            int decodedCount = 0;

            using (var renderer = new VideoDisplayRenderer(dispatcher: null)
            {
                OnFrameDecoded = (w, h) =>
                {
                    decodedW = w;
                    decodedH = h;
                    if (Interlocked.Increment(ref decodedCount) >= 3)
                        decodedThree.Set();
                },
            })
            using (var client = new QuadrumPeerClient(trustStore, renderer))
            {
                bool certCallbackCalled = false;
                var (ok, err, _) = await client.ConnectAsync(
                    "127.0.0.1",
                    server.BoundPort,
                    approveCertificate: _ => { certCallbackCalled = true; return true; },
                    promptPin: () => null);

                Assert.True(ok, err);
                Assert.False(certCallbackCalled); // Already trusted!
                Assert.Equal("Lab-Box", client.RemoteHostName);

                var windows = await client.ListWindowsAsync();
                Assert.NotNull(windows);

                await client.StartStreamAsync(windowId: 0, fps: 30, audioEnabled: false);
                Assert.True(decodedThree.Wait(TimeSpan.FromSeconds(6)), "Expected >= 3 live H.264 frames decoded over TLS 1.3.");
                Assert.Equal(320, decodedW);
                Assert.Equal(240, decodedH);
                Assert.True(renderer.TotalDecodedFrames >= 3);

                // 4. Switching what is shown, again and again, keeps the session
                bool dropped = false;
                client.Disconnected += _ => dropped = true;
                for (int i = 0; i < 10; i++)
                {
                    await client.StartStreamAsync(windowId: 0, fps: 60, audioEnabled: false);
                    await Task.Delay(60);
                }
                decodedCount = 0;
                decodedThree.Reset();
                Assert.True(decodedThree.Wait(TimeSpan.FromSeconds(6)), "The picture stopped after switching.");
                Assert.False(dropped);
            }
        }
        finally
        {
            try { Directory.Delete(hostDir, recursive: true); } catch { }
            try { Directory.Delete(clientDir, recursive: true); } catch { }
        }
    }
}

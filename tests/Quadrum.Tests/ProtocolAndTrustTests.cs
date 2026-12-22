using System.IO;
using Quadrum.Core;
using Quadrum.Core.Protocol;
using Xunit;

namespace Quadrum.Tests;

public sealed class ProtocolAndTrustTests
{
    [Fact]
    public void QuadrumTlsIdentity_PersistsCertificateAndBindsPinProofToCert()
    {
        string dir = Path.Combine(Path.GetTempPath(), "quadrum-test-id-" + Guid.NewGuid().ToString("N"));
        try
        {
            using var cert1 = QuadrumTlsIdentity.LoadOrCreateHostCertificate(dir, "TestHost");
            string fp1 = QuadrumTlsIdentity.Sha256Fingerprint(cert1);
            Assert.Contains(":", fp1);
            Assert.Equal(95, fp1.Length); // 32 bytes * 2 hex + 31 colons

            using var cert2 = QuadrumTlsIdentity.LoadOrCreateHostCertificate(dir, "TestHost");
            string fp2 = QuadrumTlsIdentity.Sha256Fingerprint(cert2);
            Assert.Equal(fp1, fp2);

            string nonce = QuadrumTlsIdentity.GenerateNonceHex();
            string proof = QuadrumTlsIdentity.ComputePinProof("123456", nonce, fp1);

            Assert.True(QuadrumTlsIdentity.VerifyPinProof("123456", nonce, fp1, proof));
            Assert.False(QuadrumTlsIdentity.VerifyPinProof("000000", nonce, fp1, proof));
            Assert.False(QuadrumTlsIdentity.VerifyPinProof("123456", "wrong-nonce", fp1, proof));
            Assert.False(QuadrumTlsIdentity.VerifyPinProof("123456", nonce, "AA:BB:CC", proof));
        }
        finally
        {
            try { Directory.Delete(dir, recursive: true); } catch { }
        }
    }

    [Fact]
    public void TrustedHostStore_TracksFirstTimeTrustedAndChangedFingerprints()
    {
        string dir = Directory.CreateTempSubdirectory("quadrum-test-trust-").FullName;
        try
        {
            string key = TrustedHostStore.MakeHostKey("Office-PC.local", 39481);
            var store = new TrustedHostStore(dir);
            var openWindow = new TrustedHostStore(dir);

            var first = store.Check(key, "AA:11", "CN=Office", "CN=Office");
            Assert.Equal(CertTrustStatus.FirstTime, first.Status);
            Assert.Null(first.PreviousFingerprint);

            store.Trust(key, "AA:11", "CN=Office", "CN=Office");

            // A window that was already open keeps the first computer when it saves another
            openWindow.Trust("other-pc:39481", "CC:33", "CN=Other", "CN=Other");

            // Reload from disk to verify persistence
            var reloaded = new TrustedHostStore(dir);
            var ok = reloaded.Check(key, "AA:11", "CN=Office", "CN=Office");
            Assert.Equal(CertTrustStatus.Trusted, ok.Status);

            // Card 2566A: changed certificate produces Changed status with both fingerprints
            var changed = reloaded.Check(key, "BB:22", "CN=Office", "CN=Office");
            Assert.Equal(CertTrustStatus.Changed, changed.Status);
            Assert.Equal("AA:11", changed.PreviousFingerprint);
            Assert.Equal("BB:22", changed.PresentedFingerprint);
        }
        finally
        {
            try { Directory.Delete(dir, recursive: true); } catch { }
        }
    }

    [Fact]
    public async Task QuadrumFraming_RoundTripsControlVideoAndAudioFrames()
    {
        using var ms = new MemoryStream();
        using var gate = new SemaphoreSlim(1, 1);

        await QuadrumFraming.WriteControlAsync(ms, gate, new ControlMessage
        {
            Type = "start_stream",
            WindowId = 77,
            Fps = 45,
            AudioEnabled = true,
        }, CancellationToken.None);

        await QuadrumFraming.WriteVideoAsync(ms, gate, new EncodedVideoPacket
        {
            Codec = EncodedVideoPacket.CodecH264,
            Flags = EncodedVideoPacket.FlagKeyframe,
            WindowId = 77,
            TimestampUs = 123_456,
            Width = 1280,
            Height = 720,
            Data = [0x00, 0x00, 0x00, 0x01, 0x67, 0x42],
        }, CancellationToken.None);

        await QuadrumFraming.WriteAudioAsync(ms, gate, new EncodedAudioPacket
        {
            SampleRate = 48000u,
            Channels = 2,
            TimestampUs = 999_000,
            Data = [0xDE, 0xAD, 0xBE, 0xEF],
        }, CancellationToken.None);

        ms.Position = 0;

        var f1 = await QuadrumFraming.ReadFrameAsync(ms, CancellationToken.None);
        Assert.NotNull(f1);
        Assert.Equal(QuadrumFrameKind.Control, f1.Value.Kind);
        var ctrl = QuadrumFraming.DecodeControl(f1.Value.Payload);
        Assert.NotNull(ctrl);
        Assert.Equal("start_stream", ctrl.Type);
        Assert.Equal(77u, ctrl.WindowId);
        Assert.Equal(45, ctrl.Fps);
        Assert.True(ctrl.AudioEnabled);

        var f2 = await QuadrumFraming.ReadFrameAsync(ms, CancellationToken.None);
        Assert.NotNull(f2);
        Assert.Equal(QuadrumFrameKind.Video, f2.Value.Kind);
        var vid = QuadrumFraming.DecodeVideo(f2.Value.Payload);
        Assert.Equal(EncodedVideoPacket.CodecH264, vid.Codec);
        Assert.True(vid.IsKeyframe);
        Assert.Equal(77u, vid.WindowId);
        Assert.Equal(123_456UL, vid.TimestampUs);
        Assert.Equal(1280, vid.Width);
        Assert.Equal(720, vid.Height);
        Assert.Equal([0x00, 0x00, 0x00, 0x01, 0x67, 0x42], vid.Data);

        var f3 = await QuadrumFraming.ReadFrameAsync(ms, CancellationToken.None);
        Assert.NotNull(f3);
        Assert.Equal(QuadrumFrameKind.Audio, f3.Value.Kind);
        var aud = QuadrumFraming.DecodeAudio(f3.Value.Payload);
        Assert.Equal(48000u, aud.SampleRate);
        Assert.Equal((byte)2, aud.Channels);
        Assert.Equal(999_000UL, aud.TimestampUs);
        Assert.Equal([0xDE, 0xAD, 0xBE, 0xEF], aud.Data);
    }
}

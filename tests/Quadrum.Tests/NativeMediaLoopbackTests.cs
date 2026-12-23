using Quadrum.Core;
using Quadrum.Media;
using Xunit;

namespace Quadrum.Tests;

/// <summary>
/// Live native integration test verifying OpenUU's MIT <c>quadrum_media.dll</c> Media Foundation H.264
/// encoder -> Annex-B bitstream -> <see cref="VideoDisplayRenderer"/> decoder pipeline end-to-end (card 2910A).
/// </summary>
public sealed class NativeMediaLoopbackTests
{
    [Fact]
    public unsafe void QuadrumMediaDll_EncodesAndDecodesSyntheticH264FrameThroughRenderer()
    {
        Assert.Equal(0, QuadrumMediaNative.openuu_media_startup());

        const int w = 320;
        const int h = 240;
        const int stride = w * 4;

        IntPtr encoder = QuadrumMediaNative.openuu_encoder_create(
            w, h, 30, 1_500_000, EncodedVideoPacket.CodecH264, out byte actualCodec, out _);
        Assert.NotEqual(IntPtr.Zero, encoder);

        using var decodedEvent = new ManualResetEventSlim(false);
        int decodedW = 0;
        int decodedH = 0;

        using var renderer = new VideoDisplayRenderer(dispatcher: null)
        {
            OnFrameDecoded = (dw, dh) =>
            {
                decodedW = dw;
                decodedH = dh;
                decodedEvent.Set();
            },
        };

        try
        {
            byte[] bgra = new byte[w * h * 4];
            byte[] outBuf = new byte[512 * 1024];
            QuadrumMediaNative.openuu_encoder_force_keyframe(encoder);

            int emittedPackets = 0;
            for (int f = 0; f < 12; f++)
            {
                // Paint a changing gradient frame so the encoder emits real IDR + P frames
                for (int y = 0; y < h; y++)
                {
                    for (int x = 0; x < w; x++)
                    {
                        int idx = y * stride + x * 4;
                        bgra[idx + 0] = (byte)((x + f * 17) & 0xFF);
                        bgra[idx + 1] = (byte)((y + f * 9) & 0xFF);
                        bgra[idx + 2] = (byte)(64 + ((x + y) & 0x7F));
                        bgra[idx + 3] = 255;
                    }
                }

                ulong ptsUs = (ulong)f * 33_333UL;
                int len;
                byte isKey;
                fixed (byte* pIn = bgra)
                fixed (byte* pOut = outBuf)
                {
                    len = QuadrumMediaNative.openuu_encoder_encode_bgra(
                        encoder, pIn, stride, ptsUs, pOut, outBuf.Length, out isKey);
                }

                if (len > 0)
                {
                    emittedPackets++;
                    byte[] copy = new byte[len];
                    Buffer.BlockCopy(outBuf, 0, copy, 0, len);
                    renderer.Enqueue(new EncodedVideoPacket
                    {
                        Codec = actualCodec == 0 ? EncodedVideoPacket.CodecH264 : actualCodec,
                        Flags = isKey != 0 ? EncodedVideoPacket.FlagKeyframe : (byte)0,
                        WindowId = 1,
                        TimestampUs = ptsUs,
                        Width = w,
                        Height = h,
                        Data = copy,
                    });
                }
            }

            Assert.True(emittedPackets > 0, "Expected Media Foundation H.264 encoder to emit at least one Annex-B frame.");
            Assert.True(decodedEvent.Wait(TimeSpan.FromSeconds(5)), "Expected VideoDisplayRenderer to decode at least one H.264 frame.");
            Assert.Equal(w, decodedW);
            Assert.Equal(h, decodedH);
            Assert.True(renderer.TotalDecodedFrames > 0);
        }
        finally
        {
            QuadrumMediaNative.openuu_encoder_destroy(encoder);
        }
    }

    /// <summary>The picture kept from before a size change must not be read with the new size.</summary>
    [Fact]
    public unsafe void Decoder_FollowsAStreamThatChangesSize()
    {
        Assert.Equal(0, QuadrumMediaNative.openuu_media_startup());
        IntPtr decoder = QuadrumMediaNative.openuu_decoder_create(EncodedVideoPacket.CodecH264);
        try
        {
            ulong timeUs = 0;
            foreach (var (w, h) in new[] { (320, 240), (1280, 720), (320, 240) })
            {
                IntPtr encoder = QuadrumMediaNative.openuu_encoder_create(w, h, 30, 1_500_000, EncodedVideoPacket.CodecH264, out _, out _);
                try
                {
                    byte[] picture = new byte[w * h * 4];
                    byte[] packet = new byte[512 * 1024];
                    byte[] decoded = new byte[1280 * 720 * 4];
                    bool sawSize = false;
                    for (int f = 0; f < 12; f++)
                    {
                        Array.Fill(picture, (byte)(40 + f * 10));
                        fixed (byte* pPicture = picture)
                        fixed (byte* pPacket = packet)
                        fixed (byte* pDecoded = decoded)
                        {
                            int length = QuadrumMediaNative.openuu_encoder_encode_bgra(
                                encoder, pPicture, w * 4, timeUs += 33_333, pPacket, packet.Length, out _);
                            if (length <= 0) continue;
                            int rc = QuadrumMediaNative.openuu_decoder_decode_annexb(
                                decoder, pPacket, length, timeUs, pDecoded, 0, decoded.Length, out int dw, out int dh);
                            sawSize |= rc == 1 && dw == w && dh == h;
                        }
                    }
                    Assert.True(sawSize, $"No {w}x{h} picture came out.");
                }
                finally
                {
                    QuadrumMediaNative.openuu_encoder_destroy(encoder);
                }
            }
        }
        finally
        {
            QuadrumMediaNative.openuu_decoder_destroy(decoder);
        }
    }
}

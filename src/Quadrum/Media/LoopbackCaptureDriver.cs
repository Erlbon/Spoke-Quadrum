using System.Diagnostics;
using Quadrum.Core;

namespace Quadrum.Media;

/// <summary>
/// Local capture -> Media Foundation H.264 encode -> <see cref="VideoDisplayRenderer"/> decode loopback driver.
/// Proves OpenUU's MIT <c>quadrum_media.dll</c> capture and video decode pipeline end-to-end inside Quadrum
/// without requiring any Rust transport or external relay (card 2910A).
/// </summary>
public sealed class LoopbackCaptureDriver : IDisposable
{
    private readonly IntPtr _targetHwnd;
    private readonly VideoDisplayRenderer _renderer;
    private readonly int _fps;
    private CancellationTokenSource? _cts;
    private Task? _task;

    public Action<string>? OnStatusChanged { get; set; }

    public LoopbackCaptureDriver(IntPtr targetHwnd, VideoDisplayRenderer renderer, int fps = 30)
    {
        _targetHwnd = targetHwnd;
        _renderer = renderer;
        _fps = Math.Clamp(fps, 10, 60);
    }

    public void Start()
    {
        Stop();
        _cts = new CancellationTokenSource();
        var ct = _cts.Token;
        _task = Task.Factory.StartNew(() => RunLoop(ct), ct, TaskCreationOptions.LongRunning, TaskScheduler.Default);
    }

    public void Stop()
    {
        if (_cts == null) return;
        _cts.Cancel();
        try { _task?.Wait(1000); } catch { }
        _cts.Dispose();
        _cts = null;
        _task = null;
    }

    public void Dispose() => Stop();

    private unsafe void RunLoop(CancellationToken ct)
    {
        QuadrumMediaNative.openuu_media_startup();

        IntPtr dxgi = IntPtr.Zero;
        int rawW = 1280;
        int rawH = 720;
        if (_targetHwnd == IntPtr.Zero)
        {
            dxgi = QuadrumMediaNative.openuu_dxgi_capturer_create(screen: 0, out int sw, out int sh);
            if (sw > 0 && sh > 0)
            {
                rawW = sw;
                rawH = sh;
            }
        }

        var (encW, encH) = DisplayMath.AlignEvenVideoSize(rawW, rawH, maxLongEdge: 1280);
        IntPtr encoder = QuadrumMediaNative.openuu_encoder_create(
            encW, encH, _fps, 4_000_000, EncodedVideoPacket.CodecH264, out byte actualCodec, out byte isHw);

        if (encoder == IntPtr.Zero)
        {
            if (dxgi != IntPtr.Zero) QuadrumMediaNative.openuu_dxgi_capturer_destroy(dxgi);
            OnStatusChanged?.Invoke("Media Foundation H.264 encoder unavailable");
            return;
        }

        OnStatusChanged?.Invoke(isHw != 0 ? "Loopback · H.264 HW" : "Loopback · H.264 SW");

        byte[] bgra = new byte[encW * encH * 4];
        byte[] annexB = new byte[1024 * 1024];
        int stride = encW * 4;
        ulong lastHash = 0;
        var clock = Stopwatch.StartNew();
        double frameIntervalMs = 1000.0 / _fps;

        try
        {
            QuadrumMediaNative.openuu_encoder_force_keyframe(encoder);
            while (!ct.IsCancellationRequested)
            {
                long t0 = clock.ElapsedMilliseconds;
                int capRc;
                ulong hash = 0;

                fixed (byte* pBgra = bgra)
                {
                    if (_targetHwnd != IntPtr.Zero)
                    {
                        capRc = QuadrumMediaNative.openuu_capture_hwnd_bgra(
                            _targetHwnd, encW, encH, pBgra, stride, out hash);
                    }
                    else if (dxgi != IntPtr.Zero)
                    {
                        capRc = QuadrumMediaNative.openuu_dxgi_capturer_grab_bgra(
                            dxgi, encW, encH, pBgra, stride, out hash);
                    }
                    else
                    {
                        capRc = -1;
                    }
                }

                if (capRc == 1 && (hash != lastHash || lastHash == 0))
                {
                    lastHash = hash;
                    ulong ptsUs = (ulong)(clock.ElapsedTicks * 1_000_000.0 / Stopwatch.Frequency);
                    int encodedLen;
                    byte isKey;
                    fixed (byte* pBgra = bgra)
                    fixed (byte* pOut = annexB)
                    {
                        encodedLen = QuadrumMediaNative.openuu_encoder_encode_bgra(
                            encoder, pBgra, stride, ptsUs, pOut, annexB.Length, out isKey);
                    }

                    if (encodedLen > 0)
                    {
                        byte[] payload = new byte[encodedLen];
                        Buffer.BlockCopy(annexB, 0, payload, 0, encodedLen);
                        _renderer.Enqueue(new EncodedVideoPacket
                        {
                            Codec = actualCodec == 0 ? EncodedVideoPacket.CodecH264 : actualCodec,
                            Flags = isKey != 0 ? EncodedVideoPacket.FlagKeyframe : (byte)0,
                            WindowId = 1,
                            TimestampUs = ptsUs,
                            Width = (ushort)encW,
                            Height = (ushort)encH,
                            Data = payload,
                        });
                    }
                }

                int sleepMs = (int)Math.Max(2, frameIntervalMs - (clock.ElapsedMilliseconds - t0));
                if (ct.WaitHandle.WaitOne(sleepMs)) break;
            }
        }
        finally
        {
            QuadrumMediaNative.openuu_encoder_destroy(encoder);
            if (dxgi != IntPtr.Zero) QuadrumMediaNative.openuu_dxgi_capturer_destroy(dxgi);
        }
    }
}

// Ported and adapted from onekb/OpenUU (MIT License, Copyright (c) 2026 onekb; see THIRD-PARTY-NOTICES.md).
// Source: https://github.com/onekb/OpenUU (apps/windows/OpenUUApp/Client/VideoDisplayRenderer.cs)
using System.Diagnostics;
using System.Threading.Channels;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Quadrum.Core;

namespace Quadrum.Media;

/// <summary>
/// Bounded-channel Media Foundation H.264 / HEVC Annex-B decoder (<c>quadrum_media.dll</c>) that decodes
/// on a dedicated background worker and blits BGRA32 frames into a WPF <see cref="WriteableBitmap"/>.
/// Shared by future OpenUU remote streams, Milestone A6 scrcpy video, and Slice 1's local capture loopback.
/// </summary>
public sealed class VideoDisplayRenderer : IDisposable
{
    private const int KeyframeRequestIntervalMs = 1000;

    private readonly Channel<EncodedVideoPacket> _channel;
    private readonly CancellationTokenSource _cts = new();
    private readonly Dispatcher? _dispatcher;
    private readonly Task _workerTask;

    private WriteableBitmap? _bitmap;
    private int _bmpWidth;
    private int _bmpHeight;
    private volatile bool _disposed;
    private volatile int _uiPresentPending;
    private int _keyframeRequestPending;
    private long _lastKeyframeRequestMs = -KeyframeRequestIntervalMs;

    private byte[] _bgraStaging = [];
    private int _stagingW;
    private int _stagingH;
    private readonly object _stagingLock = new();

    private long _totalDecodedFrames;
    private static int _hevcProbeState = -1;

    public long TotalDecodedFrames => Interlocked.Read(ref _totalDecodedFrames);
    public WriteableBitmap? CurrentBitmap => _bitmap;

    public Action<WriteableBitmap>? OnBitmapReplaced { get; set; }
    public Action<int, int>? OnFrameDecoded { get; set; }
    public Action<VideoStreamTelemetry>? OnTelemetryUpdated { get; set; }
    public Action? OnRequestKeyframe { get; set; }
    public Action<uint>? OnHevcUnsupported { get; set; }

    public VideoDisplayRenderer(Dispatcher? dispatcher = null)
    {
        _dispatcher = dispatcher ?? Application.Current?.Dispatcher;
        _channel = Channel.CreateBounded<EncodedVideoPacket>(new BoundedChannelOptions(96)
        {
            FullMode = BoundedChannelFullMode.DropOldest,
            SingleReader = true,
            SingleWriter = false,
        }, itemDropped: _ => RequestKeyframeSoon());
        _workerTask = Task.Factory.StartNew(
            DecodeLoopAsync,
            _cts.Token,
            TaskCreationOptions.LongRunning,
            TaskScheduler.Default).Unwrap();
    }

    public static bool ProbeHevcDecoderSupported()
    {
        int cached = Volatile.Read(ref _hevcProbeState);
        if (cached >= 0) return cached == 1;

        bool supported = false;
        try
        {
            QuadrumMediaNative.openuu_media_startup();
            IntPtr dec = QuadrumMediaNative.openuu_decoder_create(EncodedVideoPacket.CodecHevc);
            if (dec != IntPtr.Zero)
            {
                QuadrumMediaNative.openuu_decoder_destroy(dec);
                supported = true;
            }
        }
        catch
        {
            supported = false;
        }

        Volatile.Write(ref _hevcProbeState, supported ? 1 : 0);
        return supported;
    }

    public void Enqueue(EncodedVideoPacket packet)
    {
        if (_disposed || packet.Data is null || packet.Data.Length == 0) return;
        _channel.Writer.TryWrite(packet);
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _channel.Writer.TryComplete();
        _cts.Cancel();
    }

    /// <summary>A lost or undecodable packet damages the picture until the next full one, so ask for it, at most once a second.</summary>
    private void RequestKeyframeSoon()
    {
        if (Interlocked.Exchange(ref _keyframeRequestPending, 1) != 0) return;
        long wait = Interlocked.Read(ref _lastKeyframeRequestMs) + KeyframeRequestIntervalMs - Environment.TickCount64;
        Task.Delay((int)Math.Max(0, wait)).ContinueWith(_ =>
        {
            Interlocked.Exchange(ref _lastKeyframeRequestMs, Environment.TickCount64);
            Interlocked.Exchange(ref _keyframeRequestPending, 0);
            if (!_disposed) OnRequestKeyframe?.Invoke();
        }, TaskScheduler.Default);
    }

    private async Task DecodeLoopAsync()
    {
        QuadrumMediaNative.openuu_media_startup();

        IntPtr decoder = IntPtr.Zero;
        byte activeCodec = 0;
        bool hevcFailed = false;
        var sw = Stopwatch.StartNew();
        long windowStartMs = 0;
        int framesInWindow = 0;
        long bytesInWindow = 0;
        double decodeMsSum = 0;
        int skippedFrames = 0;

        try
        {
            var reader = _channel.Reader;
            while (await reader.WaitToReadAsync(_cts.Token).ConfigureAwait(false))
            {
                var batch = new List<EncodedVideoPacket>(8);
                while (reader.TryRead(out var pkt))
                    batch.Add(pkt);

                int startIdx = 0;
                if (batch.Count > 3)
                {
                    for (int i = batch.Count - 1; i > 0; i--)
                    {
                        if (batch[i].IsKeyframe)
                        {
                            skippedFrames += i;
                            startIdx = i;
                            break;
                        }
                    }
                }

                for (int i = startIdx; i < batch.Count; i++)
                {
                    if (_cts.IsCancellationRequested) break;
                    var packet = batch[i];
                    byte codec = packet.Codec == EncodedVideoPacket.CodecHevc
                        ? EncodedVideoPacket.CodecHevc
                        : EncodedVideoPacket.CodecH264;

                    if (codec == EncodedVideoPacket.CodecHevc && hevcFailed)
                        continue;

                    if (decoder == IntPtr.Zero || activeCodec != codec)
                    {
                        if (decoder != IntPtr.Zero)
                        {
                            QuadrumMediaNative.openuu_decoder_destroy(decoder);
                            decoder = IntPtr.Zero;
                        }
                        activeCodec = codec;
                        decoder = QuadrumMediaNative.openuu_decoder_create(activeCodec);
                        if (decoder == IntPtr.Zero)
                        {
                            if (activeCodec == EncodedVideoPacket.CodecHevc)
                            {
                                hevcFailed = true;
                                Volatile.Write(ref _hevcProbeState, 0);
                                OnHevcUnsupported?.Invoke(packet.WindowId);
                            }
                            continue;
                        }
                    }

                    double t0 = sw.Elapsed.TotalMilliseconds;
                    int rc = DecodeNativePacket(decoder, packet, out int decW, out int decH);
                    double decodeMs = Math.Max(0.01, sw.Elapsed.TotalMilliseconds - t0);

                    if (rc < 0)
                    {
                        RequestKeyframeSoon();
                        continue;
                    }

                    if (rc == 1 && decW > 0 && decH > 0)
                    {
                        Interlocked.Increment(ref _totalDecodedFrames);
                        OnFrameDecoded?.Invoke(decW, decH);
                        ScheduleUiPresent();

                        long nowMs = sw.ElapsedMilliseconds;
                        if (windowStartMs == 0) windowStartMs = nowMs;
                        framesInWindow++;
                        bytesInWindow += packet.Data.Length;
                        decodeMsSum += decodeMs;

                        double elapsedSec = (nowMs - windowStartMs) / 1000.0;
                        if (elapsedSec >= 0.5)
                        {
                            double fps = framesInWindow / elapsedSec;
                            double mbps = (bytesInWindow * 8.0) / (elapsedSec * 1_000_000.0);
                            double avgMs = decodeMsSum / Math.Max(1, framesInWindow);
                            OnTelemetryUpdated?.Invoke(new VideoStreamTelemetry(
                                fps, mbps, avgMs, decW, decH, skippedFrames, activeCodec));
                            windowStartMs = nowMs;
                            framesInWindow = 0;
                            bytesInWindow = 0;
                            decodeMsSum = 0;
                        }
                    }
                }
            }
        }
        catch (OperationCanceledException)
        {
        }
        finally
        {
            if (decoder != IntPtr.Zero)
                QuadrumMediaNative.openuu_decoder_destroy(decoder);
        }
    }

    private void ScheduleUiPresent()
    {
        if (_disposed || _dispatcher == null) return;
        if (Interlocked.Exchange(ref _uiPresentPending, 1) != 0) return;

        _dispatcher.BeginInvoke(DispatcherPriority.Render, () =>
        {
            Interlocked.Exchange(ref _uiPresentPending, 0);
            if (_disposed) return;

            lock (_stagingLock)
            {
                if (_stagingW <= 0 || _stagingH <= 0 || _bgraStaging.Length < _stagingW * _stagingH * 4)
                    return;

                if (_bitmap == null || _bmpWidth != _stagingW || _bmpHeight != _stagingH)
                {
                    _bmpWidth = _stagingW;
                    _bmpHeight = _stagingH;
                    _bitmap = new WriteableBitmap(_bmpWidth, _bmpHeight, 96, 96, PixelFormats.Bgra32, null);
                    OnBitmapReplaced?.Invoke(_bitmap);
                }

                _bitmap.Lock();
                try
                {
                    unsafe
                    {
                        int srcStride = _bmpWidth * 4;
                        int dstStride = _bitmap.BackBufferStride;
                        byte* pDst = (byte*)_bitmap.BackBuffer;
                        fixed (byte* pSrc = _bgraStaging)
                        {
                            if (srcStride == dstStride)
                            {
                                Buffer.MemoryCopy(pSrc, pDst, (long)dstStride * _bmpHeight, (long)srcStride * _bmpHeight);
                            }
                            else
                            {
                                for (int y = 0; y < _bmpHeight; y++)
                                {
                                    Buffer.MemoryCopy(
                                        pSrc + (long)y * srcStride,
                                        pDst + (long)y * dstStride,
                                        dstStride,
                                        srcStride);
                                }
                            }
                        }
                    }
                    _bitmap.AddDirtyRect(new Int32Rect(0, 0, _bmpWidth, _bmpHeight));
                }
                finally
                {
                    _bitmap.Unlock();
                }
            }
        });
    }

    private unsafe int DecodeNativePacket(IntPtr decoder, EncodedVideoPacket packet, out int decW, out int decH)
    {
        decW = 0;
        decH = 0;
        int rc;
        lock (_stagingLock)
        {
            fixed (byte* pIn = packet.Data)
            fixed (byte* pOut = _bgraStaging)
            {
                rc = QuadrumMediaNative.openuu_decoder_decode_annexb(
                    decoder,
                    pIn,
                    packet.Data.Length,
                    packet.TimestampUs,
                    _bgraStaging.Length > 0 ? pOut : null,
                    _stagingW * 4,
                    _bgraStaging.Length,
                    out decW,
                    out decH);
            }

            if (rc == 2 && decW > 0 && decH > 0)
            {
                _stagingW = decW;
                _stagingH = decH;
                _bgraStaging = new byte[decW * decH * 4];
                fixed (byte* pOut2 = _bgraStaging)
                {
                    rc = QuadrumMediaNative.openuu_decoder_copy_last_bgra(
                        decoder,
                        pOut2,
                        decW * 4,
                        _bgraStaging.Length);
                }
            }
        }
        return rc;
    }
}

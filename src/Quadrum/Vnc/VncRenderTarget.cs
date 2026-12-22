using System.Collections.Immutable;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using MarcusW.VncClient;
using MarcusW.VncClient.Rendering;

namespace Quadrum.Vnc;

/// <summary>
/// Thread-safe <see cref="IRenderTarget"/> for <c>MarcusW.VncClient</c> (MIT) that gives the VNC decode
/// thread a pinned BGRA32 staging buffer and blits it cleanly into a WPF <see cref="WriteableBitmap"/>.
/// </summary>
public sealed class VncRenderTarget : IRenderTarget, IDisposable
{
    private static readonly MarcusW.VncClient.PixelFormat Bgra32Format = new(
        name: "BGRA32",
        bitsPerPixel: 32,
        depth: 24,
        bigEndian: false,
        trueColor: true,
        hasAlpha: false,
        redMax: 255,
        greenMax: 255,
        blueMax: 255,
        alphaMax: 0,
        redShift: 16,
        greenShift: 8,
        blueShift: 0,
        alphaShift: 24);

    private readonly Dispatcher _dispatcher;
    private readonly object _lock = new();

    private byte[] _buffer = [];
    private GCHandle _pin;
    private int _width;
    private int _height;
    private WriteableBitmap? _bitmap;
    private int _bmpW;
    private int _bmpH;
    private volatile int _presentPending;
    private volatile bool _disposed;

    public Action<WriteableBitmap>? OnBitmapReplaced { get; set; }
    public Action<int, int>? OnFrameSizeChanged { get; set; }

    public int FrameWidth => Volatile.Read(ref _width);
    public int FrameHeight => Volatile.Read(ref _height);

    public VncRenderTarget(Dispatcher dispatcher)
    {
        _dispatcher = dispatcher;
    }

    public IFramebufferReference GrabFramebufferReference(MarcusW.VncClient.Size size, IImmutableSet<Screen> layout)
    {
        int w = Math.Max(1, size.Width);
        int h = Math.Max(1, size.Height);
        int needed = checked(w * h * 4); // the server picks the size: an overflow must drop the connection, not shrink the buffer

        Monitor.Enter(_lock);
        try
        {
            if (_buffer.Length < needed)
            {
                if (_pin.IsAllocated) _pin.Free();
                _buffer = new byte[needed];
                _pin = GCHandle.Alloc(_buffer, GCHandleType.Pinned);
            }

            bool resized = _width != w || _height != h;
            _width = w;
            _height = h;
            if (resized) OnFrameSizeChanged?.Invoke(w, h);

            return new FramebufferRef(this, _pin.AddrOfPinnedObject(), size);
        }
        catch
        {
            Monitor.Exit(_lock);
            throw;
        }
    }

    private void ReleaseReference()
    {
        Monitor.Exit(_lock);
        SchedulePresent();
    }

    private void SchedulePresent()
    {
        if (_disposed) return;
        if (Interlocked.Exchange(ref _presentPending, 1) != 0) return;

        _dispatcher.BeginInvoke(DispatcherPriority.Render, () =>
        {
            Interlocked.Exchange(ref _presentPending, 0);
            if (_disposed) return;

            lock (_lock)
            {
                if (_width <= 0 || _height <= 0 || _buffer.Length < _width * _height * 4)
                    return;

                if (_bitmap == null || _bmpW != _width || _bmpH != _height)
                {
                    _bmpW = _width;
                    _bmpH = _height;
                    _bitmap = new WriteableBitmap(_bmpW, _bmpH, 96, 96, PixelFormats.Bgra32, null);
                    OnBitmapReplaced?.Invoke(_bitmap);
                }

                _bitmap.Lock();
                try
                {
                    unsafe
                    {
                        int srcStride = _bmpW * 4;
                        int dstStride = _bitmap.BackBufferStride;
                        byte* pDst = (byte*)_bitmap.BackBuffer;
                        fixed (byte* pSrc = _buffer)
                        {
                            if (srcStride == dstStride)
                            {
                                Buffer.MemoryCopy(pSrc, pDst, (long)dstStride * _bmpH, (long)srcStride * _bmpH);
                            }
                            else
                            {
                                for (int y = 0; y < _bmpH; y++)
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
                    _bitmap.AddDirtyRect(new Int32Rect(0, 0, _bmpW, _bmpH));
                }
                finally
                {
                    _bitmap.Unlock();
                }
            }
        });
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        lock (_lock)
        {
            if (_pin.IsAllocated) _pin.Free();
            _buffer = [];
        }
    }

    private sealed class FramebufferRef(VncRenderTarget owner, IntPtr address, MarcusW.VncClient.Size size)
        : IFramebufferReference
    {
        private int _released;
        public IntPtr Address => address;
        public MarcusW.VncClient.Size Size => size;
        public MarcusW.VncClient.PixelFormat Format => Bgra32Format;
        public double HorizontalDpi => 96.0;
        public double VerticalDpi => 96.0;

        public void Dispose()
        {
            if (Interlocked.Exchange(ref _released, 1) == 0)
                owner.ReleaseReference();
        }
    }
}

using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Quadrum.Core.Protocol;

namespace Quadrum.Win32;

/// <summary>
/// This PC's clipboard, on a thread of its own: a slow program that owns it holds up no window. It uses the plain Windows
/// calls and not WPF's, which need the user's own OLE objects and so do not suit the service.
/// </summary>
public sealed class WindowsClipboard : IDisposable
{
    private const int WmClipboardUpdate = 0x031D;
    private const uint CfDib = 8, CfUnicodeText = 13, GmemMoveable = 2;
    private const int BitmapFileHeaderBytes = 14;
    private const long MaxPixels = 64_000_000; // a small file can say that it is a huge picture
    private static readonly IntPtr MessageOnlyParent = new(-3);
    private static readonly uint PngFormat = RegisterClipboardFormatW("PNG");
    private static readonly uint NoMonitors = RegisterClipboardFormatW("ExcludeClipboardContentFromMonitorProcessing");
    private static readonly uint InHistory = RegisterClipboardFormatW("CanIncludeInClipboardHistory");
    private static readonly uint InCloud = RegisterClipboardFormatW("CanUploadToCloudClipboard");

    private readonly Func<bool> _wanted;
    private readonly Action<ClipboardContent> _copied;
    private readonly Dispatcher _dispatcher;
    private IntPtr _window;
    private uint _ownChange;

    /// <param name="wanted">Says whether anyone takes what is copied here. If not, it is not read.</param>
    /// <param name="copied">Gets what somebody copied, but not what <see cref="Put"/> put there.</param>
    public WindowsClipboard(Func<bool> wanted, Action<ClipboardContent> copied)
    {
        _wanted = wanted;
        _copied = copied;
        var ready = new TaskCompletionSource<Dispatcher>();
        var thread = new Thread(() => Run(ready)) { IsBackground = true, Name = "Clipboard" };
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        _dispatcher = ready.Task.GetAwaiter().GetResult();
    }

    public void ReadNow() => _dispatcher.BeginInvoke(Read);

    public void Put(ClipboardContent content) => _dispatcher.BeginInvoke(() => Write(content));

    public void Dispose() => _dispatcher.InvokeShutdown();

    private void Run(TaskCompletionSource<Dispatcher> ready)
    {
        using var source = new HwndSource(new HwndSourceParameters("Quadrum clipboard") { ParentWindow = MessageOnlyParent, WindowStyle = 0 });
        _window = source.Handle;
        var settled = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(100) }; // one copy can tell several times
        settled.Tick += (_, _) =>
        {
            settled.Stop();
            if (GetClipboardSequenceNumber() != _ownChange) Read();
        };
        source.AddHook((IntPtr _, int message, IntPtr _, IntPtr _, ref bool _) =>
        {
            if (message == WmClipboardUpdate)
            {
                settled.Stop();
                settled.Start();
            }
            return IntPtr.Zero;
        });
        AddClipboardFormatListener(_window);
        ready.SetResult(Dispatcher.CurrentDispatcher);
        Dispatcher.Run();
        RemoveClipboardFormatListener(_window);
    }

    private void Read()
    {
        if (!_wanted() || !Open()) return;
        byte[]? text = null, png = null, dib = null;
        bool secret;
        try
        {
            secret = IsClipboardFormatAvailable(NoMonitors) || Get(InHistory) is { Length: >= 4 } allowed && BitConverter.ToInt32(allowed) == 0;
            text = Get(CfUnicodeText);
            if (text == null) png = Get(PngFormat);
            if (text == null && png == null) dib = Get(CfDib);
        }
        finally
        {
            CloseClipboard();
        }

        if (text != null)
        {
            string value = Encoding.Unicode.GetString(text);
            int end = value.IndexOf('\0');
            if (end >= 0) value = value[..end];
            if (value.Length > 0) _copied(new ClipboardContent(ClipboardContent.Text, Encoding.UTF8.GetBytes(value), secret));
        }
        else if ((png ?? PngFrom(dib)) is { } picture)
        {
            _copied(new ClipboardContent(ClipboardContent.Picture, picture, secret));
        }
    }

    private void Write(ClipboardContent content)
    {
        byte[]? text = null, dib = null;
        if (content.Kind == ClipboardContent.Text) text = Encoding.Unicode.GetBytes(Encoding.UTF8.GetString(content.Data) + '\0');
        else if (content.Kind != ClipboardContent.Picture || (dib = DibFrom(content.Data)) == null) return;

        if (!Open()) return;
        try
        {
            EmptyClipboard();
            if (content.Secret) // first, so that the history sees it in time
            {
                Set(NoMonitors, new byte[4]);
                Set(InHistory, new byte[4]);
                Set(InCloud, new byte[4]);
            }
            if (text != null) Set(CfUnicodeText, text);
            if (dib != null)
            {
                Set(PngFormat, content.Data);
                Set(CfDib, dib);
            }
        }
        finally
        {
            CloseClipboard();
        }
        _ownChange = GetClipboardSequenceNumber();
    }

    private bool Open()
    {
        for (int i = 0; i < 20; i++) // another program can have it for a moment
        {
            if (OpenClipboard(_window)) return true;
            Thread.Sleep(50);
        }
        return false;
    }

    private static byte[]? Get(uint format)
    {
        IntPtr handle = GetClipboardData(format);
        if (handle == IntPtr.Zero) return null;
        long size = (long)GlobalSize(handle);
        IntPtr from = GlobalLock(handle);
        if (from == IntPtr.Zero) return null;
        try
        {
            if (size > MaxPixels * 4 + 1024) return null;
            byte[] data = new byte[size];
            Marshal.Copy(from, data, 0, data.Length);
            return data;
        }
        finally
        {
            GlobalUnlock(handle);
        }
    }

    private static void Set(uint format, byte[] data)
    {
        IntPtr handle = GlobalAlloc(GmemMoveable, (nuint)data.Length);
        if (handle == IntPtr.Zero) return;
        Marshal.Copy(data, 0, GlobalLock(handle), data.Length);
        GlobalUnlock(handle);
        if (SetClipboardData(format, handle) == IntPtr.Zero) GlobalFree(handle); // otherwise it is Windows' own from now on
    }

    /// <summary>The clipboard has a bitmap file without its file header.</summary>
    private static byte[]? PngFrom(byte[]? dib)
    {
        if (dib == null || dib.Length < 40) return null;
        try
        {
            int header = BitConverter.ToInt32(dib, 0);
            int bits = BitConverter.ToInt16(dib, 14);
            int compression = BitConverter.ToInt32(dib, 16);
            int colours = BitConverter.ToInt32(dib, 32);
            if (colours == 0 && bits <= 8) colours = 1 << bits;
            int masks = header == 40 && compression == 3 ? 12 : 0;

            byte[] file = new byte[BitmapFileHeaderBytes + dib.Length];
            file[0] = (byte)'B';
            file[1] = (byte)'M';
            BitConverter.TryWriteBytes(file.AsSpan(2), file.Length);
            BitConverter.TryWriteBytes(file.AsSpan(10), BitmapFileHeaderBytes + header + masks + colours * 4);
            dib.CopyTo(file, BitmapFileHeaderBytes);
            return Encode(new PngBitmapEncoder(), Decode(file));
        }
        catch (Exception) // another program made it
        {
            return null;
        }
    }

    private static byte[]? DibFrom(byte[] png)
    {
        try
        {
            return Encode(new BmpBitmapEncoder(), new FormatConvertedBitmap(Decode(png), PixelFormats.Bgr32, null, 0))[BitmapFileHeaderBytes..];
        }
        catch (Exception) // the other PC made it
        {
            return null;
        }
    }

    private static BitmapFrame Decode(byte[] file)
    {
        var frame = BitmapDecoder.Create(new MemoryStream(file), BitmapCreateOptions.DelayCreation, BitmapCacheOption.None).Frames[0];
        if ((long)frame.PixelWidth * frame.PixelHeight > MaxPixels) throw new InvalidDataException("The picture is too large.");
        return frame;
    }

    private static byte[] Encode(BitmapEncoder encoder, BitmapSource picture)
    {
        using var file = new MemoryStream();
        encoder.Frames.Add(BitmapFrame.Create(picture));
        encoder.Save(file);
        return file.ToArray();
    }

    [DllImport("user32.dll")] private static extern bool AddClipboardFormatListener(IntPtr window);
    [DllImport("user32.dll")] private static extern bool RemoveClipboardFormatListener(IntPtr window);
    [DllImport("user32.dll")] private static extern uint GetClipboardSequenceNumber();
    [DllImport("user32.dll")] private static extern bool OpenClipboard(IntPtr window);
    [DllImport("user32.dll")] private static extern bool CloseClipboard();
    [DllImport("user32.dll")] private static extern bool EmptyClipboard();
    [DllImport("user32.dll")] private static extern bool IsClipboardFormatAvailable(uint format);
    [DllImport("user32.dll")] private static extern IntPtr GetClipboardData(uint format);
    [DllImport("user32.dll")] private static extern IntPtr SetClipboardData(uint format, IntPtr data);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern uint RegisterClipboardFormatW(string name);
    [DllImport("kernel32.dll")] private static extern IntPtr GlobalAlloc(uint flags, nuint bytes);
    [DllImport("kernel32.dll")] private static extern IntPtr GlobalFree(IntPtr memory);
    [DllImport("kernel32.dll")] private static extern IntPtr GlobalLock(IntPtr memory);
    [DllImport("kernel32.dll")] private static extern bool GlobalUnlock(IntPtr memory);
    [DllImport("kernel32.dll")] private static extern nuint GlobalSize(IntPtr memory);
}

using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Text;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Microsoft.Win32.SafeHandles;
using Quadrum.Core.Protocol;

namespace Quadrum.Win32;

/// <summary>
/// This PC's clipboard, on a thread of its own: a slow program that owns it, or a slow connection, holds up no window. It uses
/// the plain Windows calls and not WPF's, which need the user's own OLE objects and so do not suit the service.
/// </summary>
public sealed class WindowsClipboard : IDisposable
{
    private const int WmClipboardUpdate = 0x031D;
    private const uint CfDib = 8, CfUnicodeText = 13, CfFiles = 15, GmemMoveable = 2;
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
    private RemoteFiles? _files;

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
        OleInitialize(IntPtr.Zero);
        AddClipboardFormatListener(_window);
        ready.SetResult(Dispatcher.CurrentDispatcher);
        Dispatcher.Run();
        RemoveClipboardFormatListener(_window);
        if (_files != null && OleIsCurrentClipboard(_files) == 0) OleSetClipboard(null); // nobody can fetch them any more
    }

    private void Read()
    {
        if (!_wanted() || !Open()) return;
        byte[]? text = null, png = null, dib = null;
        string[] files;
        bool secret;
        try
        {
            secret = IsClipboardFormatAvailable(NoMonitors) || Get(InHistory) is { Length: >= 4 } allowed && BitConverter.ToInt32(allowed) == 0;
            files = FilesOf(GetClipboardData(CfFiles));
            if (files.Length == 0) text = Get(CfUnicodeText);
            if (files.Length == 0 && text == null) png = Get(PngFormat);
            if (files.Length == 0 && text == null && png == null) dib = Get(CfDib);
        }
        finally
        {
            CloseClipboard();
        }

        if (files.Length > 0)
        {
            _copied(CopiedFiles.Offer(files, AsUser));
        }
        else if (text != null)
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
        if (content.ReadFile is { } readFile)
        {
            var files = new RemoteFiles(readFile);
            if (!Repeat(() => OleSetClipboard(files) == 0)) return;
            _files = files;
            _ownChange = GetClipboardSequenceNumber();
            return;
        }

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

    private bool Open() => Repeat(() => OpenClipboard(_window));

    private static bool Repeat(Func<bool> succeeds)
    {
        for (int i = 0; i < 20; i++) // another program can have the clipboard for a moment
        {
            if (succeeds()) return true;
            Thread.Sleep(50);
        }
        return false;
    }

    /// <summary>The service is SYSTEM, and any program can put any path on the clipboard: it reads only what the signed-in user may read.</summary>
    private static byte[] AsUser(Func<byte[]> read)
    {
        using (var own = WindowsIdentity.GetCurrent())
            if (!own.IsSystem) return read();
        using var process = Process.GetCurrentProcess();
        if (!WTSQueryUserToken((uint)process.SessionId, out var user)) throw new UnauthorizedAccessException("Nobody is signed in.");
        using (user) return WindowsIdentity.RunImpersonated(user, read);
    }

    /// <summary>Lets the programs of the signed-in user fetch files from the service. Must run before anything else uses COM.</summary>
    public static void OpenToSignedInUser()
    {
        var rights = new RawSecurityDescriptor("O:SYG:SYD:(A;;0x3;;;SY)(A;;0x3;;;IU)S:(ML;;NX;;;ME)");
        byte[] bytes = new byte[rights.BinaryLength];
        rights.GetBinaryForm(bytes, 0);
        IntPtr own = Marshal.AllocHGlobal(bytes.Length + 40);
        Marshal.Copy(bytes, 0, own, bytes.Length);
        IntPtr withPointers = own + bytes.Length; // the only form that COM takes
        Marshal.WriteInt64(withPointers, BitConverter.ToUInt32(bytes) & 0x7FFFFFFF);
        for (int i = 0; i < 4; i++) // owner, group, labels, rights
            Marshal.WriteIntPtr(withPointers + 8 + 8 * i, own + BitConverter.ToInt32(bytes, 4 + 4 * i));
        Marshal.ThrowExceptionForHR(CoInitializeSecurity(withPointers, -1, IntPtr.Zero, IntPtr.Zero, 4, 2, IntPtr.Zero, 0, IntPtr.Zero));
        Marshal.FreeHGlobal(own);
    }

    private static string[] FilesOf(IntPtr drop)
    {
        if (drop == IntPtr.Zero) return [];
        var files = new string[DragQueryFileW(drop, uint.MaxValue, null, 0)];
        for (uint i = 0; i < files.Length; i++)
        {
            var path = new char[DragQueryFileW(drop, i, null, 0) + 1];
            DragQueryFileW(drop, i, path, (uint)path.Length);
            files[i] = new string(path, 0, path.Length - 1);
        }
        return files;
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
    [DllImport("shell32.dll", CharSet = CharSet.Unicode)] private static extern uint DragQueryFileW(IntPtr drop, uint file, [Out] char[]? path, uint length);
    [DllImport("wtsapi32.dll", SetLastError = true)] private static extern bool WTSQueryUserToken(uint session, out SafeAccessTokenHandle user);
    [DllImport("ole32.dll")] private static extern int CoInitializeSecurity(IntPtr rights, int services, IntPtr service, IntPtr reserved1, uint authentication, uint impersonation, IntPtr list, uint capabilities, IntPtr reserved2);
    [DllImport("ole32.dll")] private static extern int OleInitialize(IntPtr reserved);
    [DllImport("ole32.dll")] private static extern int OleSetClipboard(System.Runtime.InteropServices.ComTypes.IDataObject? data);
    [DllImport("ole32.dll")] private static extern int OleIsCurrentClipboard(System.Runtime.InteropServices.ComTypes.IDataObject data);
    [DllImport("kernel32.dll")] private static extern IntPtr GlobalAlloc(uint flags, nuint bytes);
    [DllImport("kernel32.dll")] private static extern IntPtr GlobalFree(IntPtr memory);
    [DllImport("kernel32.dll")] private static extern IntPtr GlobalLock(IntPtr memory);
    [DllImport("kernel32.dll")] private static extern bool GlobalUnlock(IntPtr memory);
    [DllImport("kernel32.dll")] private static extern nuint GlobalSize(IntPtr memory);
}

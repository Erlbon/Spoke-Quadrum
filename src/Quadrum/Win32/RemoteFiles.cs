using System.Buffers.Binary;
using System.IO;
using System.Runtime.InteropServices;
using System.Runtime.InteropServices.ComTypes;
using System.Text;
using Quadrum.Core.Protocol;

namespace Quadrum.Win32;

/// <summary>
/// Files of the other computer on this PC's clipboard. Explorer asks for the list and the contents only when somebody pastes,
/// and shows its own progress and errors.
/// </summary>
internal sealed class RemoteFiles(ReadCopiedFile read) : IDataObject, IDataObjectAsyncCapability
{
    private const int NotThisFormat = unchecked((int)0x80040064), NoAdvice = unchecked((int)0x80040003), NotImplemented = unchecked((int)0x80004001);
    private const int SameFormat = 0x00040130;
    private const int DescriptorBytes = 592;
    private const uint HasAttributes = 0x04, HasWriteTime = 0x20, HasSize = 0x40, ShowProgress = 0x4000, IsUnicode = 0x80000000;
    private const int FolderAttribute = 0x10, NormalAttribute = 0x80;
    private static readonly short Descriptors = Format("FileGroupDescriptorW"), Contents = Format("FileContents"), Effect = Format("Preferred DropEffect");

    private readonly Lazy<CopiedFile[]> _files = new(() => CopiedFiles.ListAsync(read).GetAwaiter().GetResult());
    private bool _busy;

    private static short Format(string name) => unchecked((short)RegisterClipboardFormatW(name));

    private static FORMATETC Offer(short format, TYMED medium) =>
        new() { cfFormat = format, dwAspect = DVASPECT.DVASPECT_CONTENT, lindex = -1, tymed = medium };

    private static readonly FORMATETC[] Offers =
        [Offer(Descriptors, TYMED.TYMED_HGLOBAL), Offer(Contents, TYMED.TYMED_ISTREAM), Offer(Effect, TYMED.TYMED_HGLOBAL)];

    public void GetData(ref FORMATETC format, out STGMEDIUM medium)
    {
        if (QueryGetData(ref format) != 0) throw new COMException("Not in this format.", NotThisFormat);
        medium = default;
        if (format.cfFormat == Contents)
        {
            medium.tymed = TYMED.TYMED_ISTREAM;
            medium.unionmember = Marshal.GetComInterfaceForObject<RemoteFileStream, IStream>(
                new RemoteFileStream(read, format.lindex, _files.Value[format.lindex]));
            return;
        }
        byte[] data = format.cfFormat == Effect ? [1, 0, 0, 0] : DescribeAll(_files.Value); // 1: copy
        medium.tymed = TYMED.TYMED_HGLOBAL;
        medium.unionmember = Marshal.AllocHGlobal(data.Length);
        Marshal.Copy(data, 0, medium.unionmember, data.Length);
    }

    private static byte[] DescribeAll(CopiedFile[] files)
    {
        byte[] all = new byte[4 + files.Length * DescriptorBytes];
        BinaryPrimitives.WriteInt32LittleEndian(all, files.Length);
        for (int i = 0; i < files.Length; i++)
        {
            var one = all.AsSpan(4 + i * DescriptorBytes, DescriptorBytes);
            var file = files[i];
            BinaryPrimitives.WriteUInt32LittleEndian(one, HasAttributes | HasWriteTime | ShowProgress | IsUnicode | (file.Folder ? 0 : HasSize));
            BinaryPrimitives.WriteInt32LittleEndian(one[36..], file.Folder ? FolderAttribute : NormalAttribute);
            BinaryPrimitives.WriteInt64LittleEndian(one[56..], file.Modified.Year > 1601 ? file.Modified.ToFileTimeUtc() : 0);
            BinaryPrimitives.WriteInt32LittleEndian(one[64..], (int)(file.Size >> 32));
            BinaryPrimitives.WriteInt32LittleEndian(one[68..], unchecked((int)file.Size));
            Encoding.Unicode.GetBytes(file.Path, one[72..]);
        }
        return all;
    }

    public int QueryGetData(ref FORMATETC format)
    {
        foreach (var offer in Offers)
            if (offer.cfFormat == format.cfFormat && (offer.tymed & format.tymed) != 0) return 0;
        return NotThisFormat;
    }

    public IEnumFORMATETC EnumFormatEtc(DATADIR direction)
    {
        if (direction != DATADIR.DATADIR_GET) throw new COMException("Nothing can be put in.", NotImplemented);
        Marshal.ThrowExceptionForHR(SHCreateStdEnumFmtEtc(Offers.Length, Offers, out var all));
        return all;
    }

    /// <summary>Explorer tells how the paste went. Nothing here needs it.</summary>
    public void SetData(ref FORMATETC format, ref STGMEDIUM medium, bool release)
    {
        if (release) ReleaseStgMedium(ref medium);
    }

    public int GetCanonicalFormatEtc(ref FORMATETC given, out FORMATETC same)
    {
        same = given;
        return SameFormat;
    }

    public void GetDataHere(ref FORMATETC format, ref STGMEDIUM medium) => throw new COMException("Not supported.", NotImplemented);
    public int DAdvise(ref FORMATETC format, ADVF flags, IAdviseSink sink, out int connection) { connection = 0; return NoAdvice; }
    public void DUnadvise(int connection) => throw new COMException("Not supported.", NoAdvice);
    public int EnumDAdvise(out IEnumSTATDATA? all) { all = null; return NoAdvice; }

    // With these, Explorer copies in the background, and its window stays usable
    public void SetAsyncMode(bool on) { }
    public void GetAsyncMode(out bool on) => on = true;
    public void StartOperation(IBindCtx? reserved) => _busy = true;
    public void InOperation(out bool busy) => busy = _busy;
    public void EndOperation(int result, IBindCtx? reserved, uint effects) => _busy = false;

    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern uint RegisterClipboardFormatW(string name);
    [DllImport("shell32.dll")] private static extern int SHCreateStdEnumFmtEtc(int count, FORMATETC[] formats, out IEnumFORMATETC all);
    [DllImport("ole32.dll")] private static extern void ReleaseStgMedium(ref STGMEDIUM medium);
}

[ComImport, Guid("3D8B0590-F691-11D2-8EA9-006097DF5BD4"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
internal interface IDataObjectAsyncCapability
{
    void SetAsyncMode([MarshalAs(UnmanagedType.Bool)] bool on);
    void GetAsyncMode([MarshalAs(UnmanagedType.Bool)] out bool on);
    void StartOperation(IBindCtx? reserved);
    void InOperation([MarshalAs(UnmanagedType.Bool)] out bool busy);
    void EndOperation(int result, IBindCtx? reserved, uint effects);
}

/// <summary>One file of the other computer. It asks for a few pieces ahead, so that the way there and back does not slow it down.</summary>
internal sealed class RemoteFileStream(ReadCopiedFile read, int file, CopiedFile about) : IStream
{
    private const int PiecesAhead = 4;
    private const int StreamType = 2;

    private readonly Queue<Task<byte[]>> _ahead = [];
    private long _next; // where the piece after the last one asked for begins
    private byte[] _piece = [];
    private int _used;
    private long _position;

    public void Read(byte[] buffer, int count, IntPtr readCount)
    {
        int done = 0;
        while (done < count)
        {
            if (_used == _piece.Length && !NextPiece()) break;
            int n = Math.Min(count - done, _piece.Length - _used);
            Array.Copy(_piece, _used, buffer, done, n);
            _used += n;
            done += n;
        }
        _position += done;
        if (readCount != IntPtr.Zero) Marshal.WriteInt32(readCount, done);
    }

    private bool NextPiece()
    {
        while (_ahead.Count < PiecesAhead && _next < about.Size)
        {
            _ahead.Enqueue(read(file, _next, ClipboardLane.MaxReadBytes));
            _next += ClipboardLane.MaxReadBytes;
        }
        if (_ahead.Count == 0) return false;
        _piece = _ahead.Dequeue().GetAwaiter().GetResult();
        _used = 0;
        return _piece.Length > 0;
    }

    public void Seek(long move, int origin, IntPtr newPosition)
    {
        long to = origin switch { 0 => move, 1 => _position + move, _ => about.Size + move };
        if (to != _position)
        {
            _ahead.Clear();
            _piece = [];
            _used = 0;
            _position = _next = to;
        }
        if (newPosition != IntPtr.Zero) Marshal.WriteInt64(newPosition, to);
    }

    public void Stat(out STATSTG info, int flags) => info = new STATSTG { cbSize = about.Size, type = StreamType };

    public void Clone(out IStream copy) => throw new NotSupportedException();
    public void Commit(int flags) { }
    public void CopyTo(IStream to, long count, IntPtr readCount, IntPtr written) => throw new NotSupportedException();
    public void LockRegion(long offset, long count, int type) => throw new NotSupportedException();
    public void Revert() => throw new NotSupportedException();
    public void SetSize(long size) => throw new NotSupportedException();
    public void UnlockRegion(long offset, long count, int type) => throw new NotSupportedException();
    public void Write(byte[] buffer, int count, IntPtr written) => throw new NotSupportedException();
}

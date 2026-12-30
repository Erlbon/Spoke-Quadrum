using System.Buffers.Binary;
using System.Collections.Concurrent;

namespace Quadrum.Core.Protocol;

/// <summary>Reads a piece of a copied file. File -1 is the list of the files. Fewer bytes than asked for: the end.</summary>
public delegate Task<byte[]> ReadCopiedFile(int file, long offset, int count);

/// <param name="Kind">1: text in UTF-8. 2: a picture as PNG. 3: files, with only an id as data (card 4442B).</param>
/// <param name="Secret">The program it came from, such as a password manager, keeps it out of the clipboard history.</param>
public sealed record ClipboardContent(byte Kind, byte[] Data, bool Secret)
{
    public const byte Text = 1;
    public const byte Picture = 2;
    public const byte Files = 3;
    public const int MaxBytes = 64 * 1024 * 1024;

    /// <summary>The files themselves, which are read only when somebody pastes them.</summary>
    public ReadCopiedFile? ReadFile { get; init; }

    internal bool SameAs(ClipboardContent? other) => other != null && other.Kind == Kind && other.Data.AsSpan().SequenceEqual(Data);
}

/// <summary>
/// The clipboard on one connection (card 4440A). It goes in small pieces, so that a large picture does not hold up the screen.
/// Piece: [u8 kind][u8 flags][data]. Of files, the other side asks for what it wants:
/// request [u8 4][u8 0][i32 number][16 bytes id][i32 file][i64 offset][i32 count], answer [u8 5][u8 1 = read][i32 number][data].
/// </summary>
public sealed class ClipboardLane(Func<ReadOnlyMemory<byte>, Task> writePiece)
{
    public const int MaxReadBytes = 256 * 1024;
    private const int PieceBytes = 32 * 1024; // the host takes no more than 64 KB in the first frame after the sign-in
    private const byte First = 1, Last = 2, Secret = 4;
    private const byte ReadRequest = 4, ReadAnswer = 5;
    private const int IdBytes = 16;
    private const int KeptOffers = 8; // somebody can copy something new while the other side still pastes
    private static readonly TimeSpan ReadTime = TimeSpan.FromSeconds(60);

    private readonly SemaphoreSlim _sending = new(1, 1);
    private readonly Queue<ClipboardContent> _offered = [];
    private readonly ConcurrentDictionary<int, TaskCompletionSource<byte[]>> _reads = new();
    private int _lastRead;
    private volatile ClipboardContent? _latest; // what both sides have: it is not sent back to where it came from
    private MemoryStream? _incoming;

    public async Task SendAsync(ClipboardContent content)
    {
        if (content.Data.Length > ClipboardContent.MaxBytes || content.SameAs(_latest)) return;
        _latest = content;
        if (content.Kind == ClipboardContent.Files)
        {
            lock (_offered)
            {
                _offered.Enqueue(content);
                if (_offered.Count > KeptOffers) _offered.Dequeue();
            }
        }
        await _sending.WaitAsync().ConfigureAwait(false);
        try
        {
            for (int at = 0; ReferenceEquals(_latest, content);) // something newer ends it, and starts with its own first piece
            {
                int length = Math.Min(PieceBytes, content.Data.Length - at);
                bool last = at + length == content.Data.Length;
                byte[] piece = new byte[2 + length];
                piece[0] = content.Kind;
                piece[1] = (byte)((at == 0 ? First : 0) | (last ? Last : 0) | (content.Secret ? Secret : 0));
                content.Data.AsSpan(at, length).CopyTo(piece.AsSpan(2));
                await writePiece(piece).ConfigureAwait(false);
                if (last) return;
                at += length;
            }
        }
        catch
        {
            _latest = null; // the connection broke: the next one gets it again
        }
        finally
        {
            _sending.Release();
        }
    }

    /// <summary>Takes one piece. Returns the content when it is complete.</summary>
    public ClipboardContent? Receive(byte[] piece)
    {
        if (piece.Length < 2) return null;
        if (piece[0] == ReadRequest)
        {
            if (piece.Length == 6 + IdBytes + 16) _ = AnswerAsync(piece);
            return null;
        }
        if (piece[0] == ReadAnswer)
        {
            if (piece.Length >= 6 && _reads.TryRemove(BinaryPrimitives.ReadInt32BigEndian(piece.AsSpan(2)), out var read))
            {
                if (piece[1] == 1) read.TrySetResult(piece[6..]);
                else read.TrySetException(new IOException("The other computer could not read the file."));
            }
            return null;
        }

        if ((piece[1] & First) != 0) _incoming = new MemoryStream();
        if (_incoming == null) return null;
        if (_incoming.Length + piece.Length - 2 > ClipboardContent.MaxBytes)
        {
            _incoming = null;
            return null;
        }
        _incoming.Write(piece, 2, piece.Length - 2);
        if ((piece[1] & Last) == 0) return null;
        var content = new ClipboardContent(piece[0], _incoming.ToArray(), (piece[1] & Secret) != 0);
        _incoming = null;
        if (content.Kind == ClipboardContent.Files)
        {
            if (content.Data.Length != IdBytes) return null;
            content = content with { ReadFile = (file, offset, count) => ReadAsync(content.Data, file, offset, count) };
        }
        return _latest = content;
    }

    /// <summary>The connection ended: nobody waits any longer for a file.</summary>
    public void DropReads()
    {
        foreach (int number in _reads.Keys)
            if (_reads.TryRemove(number, out var read)) read.TrySetException(new IOException("The connection ended."));
    }

    private async Task<byte[]> ReadAsync(byte[] id, int file, long offset, int count)
    {
        int number = Interlocked.Increment(ref _lastRead);
        byte[] request = new byte[6 + IdBytes + 16];
        request[0] = ReadRequest;
        BinaryPrimitives.WriteInt32BigEndian(request.AsSpan(2), number);
        id.CopyTo(request, 6);
        BinaryPrimitives.WriteInt32BigEndian(request.AsSpan(6 + IdBytes), file);
        BinaryPrimitives.WriteInt64BigEndian(request.AsSpan(10 + IdBytes), offset);
        BinaryPrimitives.WriteInt32BigEndian(request.AsSpan(18 + IdBytes), count);

        var read = _reads[number] = new TaskCompletionSource<byte[]>(TaskCreationOptions.RunContinuationsAsynchronously);
        try
        {
            await writePiece(request).ConfigureAwait(false);
            return await read.Task.WaitAsync(ReadTime).ConfigureAwait(false);
        }
        finally
        {
            _reads.TryRemove(number, out _);
        }
    }

    private async Task AnswerAsync(byte[] request)
    {
        byte[] id = request[6..(6 + IdBytes)];
        int file = BinaryPrimitives.ReadInt32BigEndian(request.AsSpan(6 + IdBytes));
        long offset = BinaryPrimitives.ReadInt64BigEndian(request.AsSpan(10 + IdBytes));
        int count = Math.Clamp(BinaryPrimitives.ReadInt32BigEndian(request.AsSpan(18 + IdBytes)), 1, MaxReadBytes);
        ClipboardContent? offer;
        lock (_offered) offer = _offered.FirstOrDefault(o => o.Data.AsSpan().SequenceEqual(id));

        byte[]? data = null;
        try
        {
            if (offer?.ReadFile is { } read) data = await read(file, offset, count).ConfigureAwait(false);
        }
        catch (Exception) // gone, locked or not allowed: the other side tells its user
        {
        }
        byte[] answer = new byte[6 + (data?.Length ?? 0)];
        answer[0] = ReadAnswer;
        answer[1] = (byte)(data != null ? 1 : 0);
        request.AsSpan(2, 4).CopyTo(answer.AsSpan(2));
        data?.CopyTo(answer, 6);
        try { await writePiece(answer).ConfigureAwait(false); }
        catch (Exception) { } // the connection ended
    }
}

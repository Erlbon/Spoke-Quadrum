namespace Quadrum.Core.Protocol;

/// <param name="Kind">1: text in UTF-8. 2: a picture as PNG.</param>
/// <param name="Secret">The program it came from, such as a password manager, keeps it out of the clipboard history.</param>
public sealed record ClipboardContent(byte Kind, byte[] Data, bool Secret)
{
    public const byte Text = 1;
    public const byte Picture = 2;
    public const int MaxBytes = 64 * 1024 * 1024;

    internal bool SameAs(ClipboardContent? other) => other != null && other.Kind == Kind && other.Data.AsSpan().SequenceEqual(Data);
}

/// <summary>
/// The clipboard on one connection (card 4440A). It goes in small pieces, so that a large picture does not hold up the screen.
/// Piece: [u8 kind][u8 flags][data].
/// </summary>
public sealed class ClipboardLane(Func<ReadOnlyMemory<byte>, Task> writePiece)
{
    private const int PieceBytes = 32 * 1024; // the host takes no more than 64 KB in the first frame after the sign-in
    private const byte First = 1, Last = 2, Secret = 4;

    private readonly SemaphoreSlim _sending = new(1, 1);
    private volatile ClipboardContent? _latest; // what both sides have: it is not sent back to where it came from
    private MemoryStream? _incoming;

    public async Task SendAsync(ClipboardContent content)
    {
        if (content.Data.Length > ClipboardContent.MaxBytes || content.SameAs(_latest)) return;
        _latest = content;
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
        return _latest = content;
    }
}

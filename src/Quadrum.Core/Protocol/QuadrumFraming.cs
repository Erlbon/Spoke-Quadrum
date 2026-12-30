using System.Buffers.Binary;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Quadrum.Core.Protocol;

public static class QuadrumFrameKind
{
    public const byte Control = 0x01;
    public const byte Video = 0x02;
    public const byte Audio = 0x03;
    public const byte Voice = 0x04;          // a microphone, both ways; laid out as Audio
    public const byte Clipboard = 0x05;      // both ways; laid out by ClipboardLane
}

public sealed class RemoteWindowSummary
{
    public uint WindowId { get; set; }
    public string Title { get; set; } = "";
    public string ProcessName { get; set; } = "";
    public int Width { get; set; }
    public int Height { get; set; }
}

/// <param name="Number">Windows' own number for the screen. It stays the same while others come and go.</param>
public sealed record RemoteScreenSummary(int Number, int Width, int Height, bool Main);

public sealed class ControlMessage
{
    public string Type { get; set; } = "";
    public string? HostName { get; set; }
    public string? Nonce { get; set; }
    public string? PinProof { get; set; }    // for a host up to 0.1.9.2
    public bool SignIn { get; set; }         // "challenge": the host takes a Windows user instead of a PIN
    public bool CanAsk { get; set; }         // "challenge": a person at the host can let the viewer in without a password
    public string? Token { get; set; }       // "auth", "auth_token": a step of Windows' own sign-in
    public int Seconds { get; set; }         // "asking": how long the person at the host has to answer
    public bool GetsControl { get; set; }    // "asking": what happens when nobody answers
    public bool Accepted { get; set; }
    public string? Reason { get; set; }

    public uint WindowId { get; set; }
    public int Screen { get; set; }          // "start_stream", "mouse": the number of the screen; 0: the main one
    public int Fps { get; set; }
    public bool PreferHevc { get; set; }
    public bool AudioEnabled { get; set; }
    public bool MuteHost { get; set; }
    public bool Voice { get; set; }          // "auth", "auth_ack": this side can talk and be talked to
    public bool Clipboard { get; set; }      // "auth", "auth_ack", "clipboard": this side shares its clipboard
    public bool Talking { get; set; }        // "talk": this side's microphone is on
    public bool ViewOnly { get; set; }       // "auth_ack", "access": the host takes no mouse or keyboard from this viewer

    public int X { get; set; }
    public int Y { get; set; }
    public int Width { get; set; }           // "resize": the new size; "mouse": size of the picture X and Y refer to
    public int Height { get; set; }
    public string? MouseAction { get; set; } // "move", "down", "up", "wheel"
    public int Button { get; set; }          // 0=left, 1=right, 2=middle, 3=back, 4=forward
    public int WheelDelta { get; set; }

    public bool OthersMove { get; set; }     // "pointer": X and Y are where somebody else moved the pointer
    public string? Shape { get; set; }       // "pointer": the new shape as PNG in base64; empty: the ordinary arrow
    public int HotX { get; set; }
    public int HotY { get; set; }

    public ushort VirtualKey { get; set; }
    public bool IsDown { get; set; }
    public string? Text { get; set; }
    public string? Shortcut { get; set; }

    public List<RemoteWindowSummary>? Windows { get; set; }
    public List<RemoteScreenSummary>? Screens { get; set; } // "window_list": from left to right
}

public readonly struct EncodedAudioPacket
{
    public byte Channels { get; init; }
    public uint SampleRate { get; init; }
    public ulong TimestampUs { get; init; }
    public byte[] Data { get; init; }
}

/// <summary>
/// Length-prefixed binary framing over TLS for Quadrum LAN/Tailscale sessions (card 2912A).
/// Frame layout: [u8 kind][u32 BE payloadLength][payload].
/// </summary>
public static class QuadrumFraming
{
    public const int MaxPayloadBytes = 8 * 1024 * 1024;
    public const int VideoHeaderBytes = 18;
    public const int AudioHeaderBytes = 13;

    private static readonly JsonSerializerOptions JsonOpts = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    };

    public static async Task WriteFrameAsync(
        Stream stream,
        SemaphoreSlim writeLock,
        byte kind,
        ReadOnlyMemory<byte> payload,
        CancellationToken ct)
    {
        byte[] header = new byte[5];
        header[0] = kind;
        BinaryPrimitives.WriteInt32BigEndian(header.AsSpan(1, 4), payload.Length);

        await writeLock.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            await stream.WriteAsync(header, ct).ConfigureAwait(false);
            if (!payload.IsEmpty)
                await stream.WriteAsync(payload, ct).ConfigureAwait(false);
            await stream.FlushAsync(ct).ConfigureAwait(false);
        }
        finally
        {
            writeLock.Release();
        }
    }

    public static Task WriteControlAsync(Stream stream, SemaphoreSlim writeLock, ControlMessage msg, CancellationToken ct)
    {
        byte[] json = JsonSerializer.SerializeToUtf8Bytes(msg, JsonOpts);
        return WriteFrameAsync(stream, writeLock, QuadrumFrameKind.Control, json, ct);
    }

    public static Task WriteVideoAsync(Stream stream, SemaphoreSlim writeLock, EncodedVideoPacket pkt, CancellationToken ct)
    {
        byte[] buf = new byte[VideoHeaderBytes + pkt.Data.Length];
        buf[0] = pkt.Codec;
        buf[1] = pkt.Flags;
        BinaryPrimitives.WriteUInt32BigEndian(buf.AsSpan(2, 4), pkt.WindowId);
        BinaryPrimitives.WriteUInt64BigEndian(buf.AsSpan(6, 8), pkt.TimestampUs);
        BinaryPrimitives.WriteUInt16BigEndian(buf.AsSpan(14, 2), pkt.Width);
        BinaryPrimitives.WriteUInt16BigEndian(buf.AsSpan(16, 2), pkt.Height);
        Buffer.BlockCopy(pkt.Data, 0, buf, VideoHeaderBytes, pkt.Data.Length);
        return WriteFrameAsync(stream, writeLock, QuadrumFrameKind.Video, buf, ct);
    }

    public static Task WriteAudioAsync(Stream stream, SemaphoreSlim writeLock, EncodedAudioPacket pkt, CancellationToken ct, byte kind = QuadrumFrameKind.Audio)
    {
        byte[] buf = new byte[AudioHeaderBytes + pkt.Data.Length];
        buf[0] = pkt.Channels;
        BinaryPrimitives.WriteUInt32BigEndian(buf.AsSpan(1, 4), pkt.SampleRate);
        BinaryPrimitives.WriteUInt64BigEndian(buf.AsSpan(5, 8), pkt.TimestampUs);
        Buffer.BlockCopy(pkt.Data, 0, buf, AudioHeaderBytes, pkt.Data.Length);
        return WriteFrameAsync(stream, writeLock, kind, buf, ct);
    }

    public static async Task<(byte Kind, byte[] Payload)?> ReadFrameAsync(Stream stream, CancellationToken ct, int maxPayloadBytes = MaxPayloadBytes)
    {
        byte[] header = new byte[5];
        if (!await ReadExactAsync(stream, header, ct).ConfigureAwait(false))
            return null;

        byte kind = header[0];
        int len = BinaryPrimitives.ReadInt32BigEndian(header.AsSpan(1, 4));
        if (len < 0 || len > maxPayloadBytes)
            throw new InvalidDataException($"Frame payload length out of range: {len}");

        byte[] payload = len == 0 ? [] : new byte[len];
        if (len > 0 && !await ReadExactAsync(stream, payload, ct).ConfigureAwait(false))
            return null;

        return (kind, payload);
    }

    public static ControlMessage? DecodeControl(byte[] payload) =>
        JsonSerializer.Deserialize<ControlMessage>(payload, JsonOpts);

    public static EncodedVideoPacket DecodeVideo(byte[] payload)
    {
        if (payload.Length < VideoHeaderBytes)
            throw new InvalidDataException("Video frame shorter than header.");
        int dataLen = payload.Length - VideoHeaderBytes;
        byte[] data = new byte[dataLen];
        Buffer.BlockCopy(payload, VideoHeaderBytes, data, 0, dataLen);
        return new EncodedVideoPacket
        {
            Codec = payload[0],
            Flags = payload[1],
            WindowId = BinaryPrimitives.ReadUInt32BigEndian(payload.AsSpan(2, 4)),
            TimestampUs = BinaryPrimitives.ReadUInt64BigEndian(payload.AsSpan(6, 8)),
            Width = BinaryPrimitives.ReadUInt16BigEndian(payload.AsSpan(14, 2)),
            Height = BinaryPrimitives.ReadUInt16BigEndian(payload.AsSpan(16, 2)),
            Data = data,
        };
    }

    public static EncodedAudioPacket DecodeAudio(byte[] payload)
    {
        if (payload.Length < AudioHeaderBytes)
            throw new InvalidDataException("Audio frame shorter than header.");
        int dataLen = payload.Length - AudioHeaderBytes;
        byte[] data = new byte[dataLen];
        Buffer.BlockCopy(payload, AudioHeaderBytes, data, 0, dataLen);
        return new EncodedAudioPacket
        {
            Channels = payload[0],
            SampleRate = BinaryPrimitives.ReadUInt32BigEndian(payload.AsSpan(1, 4)),
            TimestampUs = BinaryPrimitives.ReadUInt64BigEndian(payload.AsSpan(5, 8)),
            Data = data,
        };
    }

    private static async Task<bool> ReadExactAsync(Stream stream, byte[] buffer, CancellationToken ct)
    {
        int read = 0;
        while (read < buffer.Length)
        {
            int n = await stream.ReadAsync(buffer.AsMemory(read, buffer.Length - read), ct).ConfigureAwait(false);
            if (n == 0) return false;
            read += n;
        }
        return true;
    }
}

namespace Quadrum.Core;

/// <summary>
/// Encoded Annex-B H.264 (codec=1) or HEVC (codec=2) video packet fed into VideoDisplayRenderer.
/// Adapted from onekb/OpenUU (MIT License; see THIRD-PARTY-NOTICES.md).
/// </summary>
public readonly struct EncodedVideoPacket
{
    public const byte CodecH264 = 1;
    public const byte CodecHevc = 2;
    public const byte FlagKeyframe = 0x01;

    public byte Codec { get; init; }
    public byte Flags { get; init; }
    public uint WindowId { get; init; }
    public ulong TimestampUs { get; init; }
    public ushort Width { get; init; }
    public ushort Height { get; init; }
    public byte[] Data { get; init; }

    public bool IsKeyframe => (Flags & FlagKeyframe) != 0;
}

public readonly record struct VideoStreamTelemetry(
    double Fps,
    double BitrateMbps,
    double AvgDecodeMs,
    int DecodedWidth,
    int DecodedHeight,
    int SkippedFrames,
    byte Codec);

public enum RemoteShortcut
{
    CtrlAltDel,
    CtrlShiftEsc,
    AltTab,
    AltF4,
    WinD,
    WinR,
}

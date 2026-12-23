using System.Buffers.Binary;
using System.IO;
using MarcusW.VncClient;
using MarcusW.VncClient.Protocol;
using MarcusW.VncClient.Protocol.Implementation.EncodingTypes.Pseudo;
using MarcusW.VncClient.Protocol.MessageTypes;

namespace Quadrum.Vnc;

/// <summary>
/// QEMU's extension for sending key positions. Without it QEMU guesses the position from the character as on a US
/// keyboard, which goes wrong when this PC or the virtual machine uses another layout.
/// </summary>
internal sealed class QemuKeyEventEncodingType : PseudoEncodingType
{
    private volatile bool _confirmed;

    public bool IsConfirmed => _confirmed;
    public override int Id => -258;
    public override string Name => "QEMU Extended Key Event";
    public override bool GetsConfirmed => true;
    public override void ReadPseudoEncoding(Stream transportStream, Rectangle rectangle) => _confirmed = true;
}

internal sealed class QemuKeyEventMessage(KeySymbol symbol, uint position, bool pressed) : IOutgoingMessage<QemuKeyEventMessageType>
{
    public KeySymbol Symbol => symbol;
    public uint Position => position;
    public bool Pressed => pressed;
    public string GetParametersOverview() => $"Pressed: {pressed}";
}

internal sealed class QemuKeyEventMessageType : IOutgoingMessageType
{
    public byte Id => 255;
    public string Name => "QEMU Extended Key Event";
    public bool IsStandardMessageType => true; // the library would otherwise refuse it; the driver checks for support

    public void WriteToTransport(IOutgoingMessage<IOutgoingMessageType> message, ITransport transport, CancellationToken cancellationToken = default)
    {
        var key = (QemuKeyEventMessage)message;
        Span<byte> buffer = stackalloc byte[12];
        buffer[0] = Id;
        buffer[1] = 0; // key event
        BinaryPrimitives.WriteUInt16BigEndian(buffer[2..], key.Pressed ? (ushort)1 : (ushort)0);
        BinaryPrimitives.WriteUInt32BigEndian(buffer[4..], (uint)key.Symbol);
        BinaryPrimitives.WriteUInt32BigEndian(buffer[8..], key.Position);
        transport.Stream.Write(buffer);
    }
}

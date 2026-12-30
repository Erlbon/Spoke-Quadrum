using System.Buffers.Binary;
using System.Text;
using MarcusW.VncClient.Output;
using MarcusW.VncClient.Protocol;
using MarcusW.VncClient.Protocol.MessageTypes;

namespace Quadrum.Vnc;

/// <summary>VNC's own clipboard text: Latin-1, with a line feed alone at the end of a line. The library only reads it.</summary>
internal sealed class ClientCutTextMessage(string text) : IOutgoingMessage<ClientCutTextMessageType>
{
    public string Text { get; } = Encoding.Latin1.GetString(Encoding.Latin1.GetBytes(text.ReplaceLineEndings("\n")));
    public string GetParametersOverview() => $"Length: {Text.Length}";
}

internal sealed class ClientCutTextMessageType : IOutgoingMessageType
{
    public byte Id => 6;
    public string Name => "ClientCutText";
    public bool IsStandardMessageType => true;

    public void WriteToTransport(IOutgoingMessage<IOutgoingMessageType> message, ITransport transport, CancellationToken cancellationToken = default)
    {
        byte[] text = Encoding.Latin1.GetBytes(((ClientCutTextMessage)message).Text);
        byte[] buffer = new byte[8 + text.Length];
        buffer[0] = Id;
        BinaryPrimitives.WriteInt32BigEndian(buffer.AsSpan(4), text.Length);
        text.CopyTo(buffer, 8);
        transport.Stream.Write(buffer);
    }
}

internal sealed class ServerOutput(Action<string> clipboardChanged) : IOutputHandler
{
    public void RingBell() { }
    public void HandleServerClipboardUpdate(string text) => clipboardChanged(text);
}

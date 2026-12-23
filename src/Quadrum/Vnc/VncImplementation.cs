using MarcusW.VncClient.Protocol;
using MarcusW.VncClient.Protocol.Implementation;
using MarcusW.VncClient.Protocol.Implementation.Services.Communication;
using MarcusW.VncClient.Protocol.Services;
using MarcusW.VncClient.Utils;

namespace Quadrum.Vnc;

/// <summary>
/// The library's protocol with its two threads made safe to stop. As shipped, the receiver only stops once the server
/// sends something, and a thread that stops because it was cancelled ends the whole process.
/// </summary>
internal sealed class VncImplementation(
    MessageTypesCollectionBuilderDelegate messageTypes,
    EncodingTypesCollectionBuilderDelegate encodingTypes)
    : DefaultImplementation(GetDefaultSecurityTypes, messageTypes, encodingTypes)
{
    public override IRfbMessageReceiver CreateMessageReceiver(RfbConnectionContext context) => new Receiver(context);
    public override IRfbMessageSender CreateMessageSender(RfbConnectionContext context) => new Sender(context);

    private sealed class Sender(RfbConnectionContext context) : RfbMessageSender(context), IRfbMessageSender
    {
        /// <summary>Lets the caller go on outside the sender's thread, which would otherwise wait a second for itself to end.</summary>
        Task IRfbMessageSender.StopSendLoopAsync() => StopSendLoopAsync().ContinueWith(_ => { }, TaskScheduler.Default);

        protected override void ThreadWorker(CancellationToken cancellationToken)
        {
            try { base.ThreadWorker(cancellationToken); }
            catch (OperationCanceledException) { } // the library's thread start lets this one through, unhandled
        }
    }

    /// <summary>
    /// Stops the library's receiver by closing the socket under it, and cancels it only after it has ended:
    /// cancelling it halfway through a message would end the process, and its class is sealed.
    /// </summary>
    private sealed class Receiver : IRfbMessageReceiver
    {
        private readonly RfbConnectionContext _context;
        private readonly RfbMessageReceiver _inner;
        private readonly TaskCompletionSource _ended = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private bool _started;

        public Receiver(RfbConnectionContext context)
        {
            _context = context;
            _inner = new RfbMessageReceiver(context);
            _inner.Failed += (_, _) => _ended.TrySetResult(); // uncancelled, its loop has no other way out
        }

        public event EventHandler<BackgroundThreadFailedEventArgs>? Failed
        {
            add => _inner.Failed += value;
            remove => _inner.Failed -= value;
        }

        public void StartReceiveLoop()
        {
            _inner.StartReceiveLoop();
            _started = true;
        }

        public Task StopReceiveLoopAsync()
        {
            _context.Transport?.Dispose();
            return _started ? _ended.Task : Task.CompletedTask;
        }

        public void Dispose()
        {
            StopReceiveLoopAsync().Wait();
            _inner.Dispose();
        }
    }
}

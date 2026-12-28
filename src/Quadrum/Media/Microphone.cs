using Quadrum.Core.Protocol;

namespace Quadrum.Media;

/// <summary>This PC's microphone, open only while it is on. Switching never waits: it is called from a window.</summary>
public sealed class Microphone : IDisposable
{
    private readonly AudioStreamer _streamer = new(AudioSource.Microphone);
    private readonly object _switching = new();
    private volatile bool _on;

    public Action<EncodedAudioPacket>? OnVoice { get; set; }

    /// <summary>There is no microphone, or Windows does not let programs use it. It is off again.</summary>
    public Action? OnFailed { get; set; }

    public Microphone()
    {
        _streamer.OnEncodedAudio = packet =>
        {
            if (_on) OnVoice?.Invoke(packet);
        };
        _streamer.OnFailed = () =>
        {
            if (!_on) return;
            _on = false;
            OnFailed?.Invoke();
        };
    }

    public void Set(bool on)
    {
        if (_on == on) return;
        _on = on;
        Task.Run(() =>
        {
            lock (_switching)
            {
                if (_on) _streamer.Start(muteHostSpeakers: false);
                else _streamer.Stop();
            }
        });
    }

    public void Dispose()
    {
        _on = false;
        lock (_switching) _streamer.Dispose();
    }
}

// Adapted from onekb/OpenUU (MIT License, Copyright (c) 2026 onekb; see THIRD-PARTY-NOTICES.md).
using Quadrum.Core;
using Quadrum.Core.Protocol;

namespace Quadrum.Peer;

/// <summary>Decodes raw AAC-LC frames from a Quadrum host and plays them through <c>quadrum_media.dll</c> WaveOut.</summary>
public sealed class AudioStreamPlayer : IDisposable
{
    private readonly object _lock = new();
    private IntPtr _decoder;
    private IntPtr _player;
    private int _sampleRate;
    private int _channels;
    private readonly short[] _pcmBuf = new short[8192];
    private volatile bool _muted;
    private volatile bool _disposed;

    public bool IsMuted => _muted;

    public void SetMuted(bool muted)
    {
        _muted = muted;
        if (muted)
        {
            lock (_lock)
            {
                if (_player != IntPtr.Zero)
                    QuadrumMediaNative.openuu_waveout_reset(_player);
            }
        }
    }

    public unsafe void Submit(EncodedAudioPacket packet)
    {
        if (_disposed || _muted || packet.Data.Length == 0) return;

        int rate = packet.SampleRate > 0 ? (int)packet.SampleRate : 48000;
        int ch = packet.Channels > 0 ? packet.Channels : 2;

        lock (_lock)
        {
            if (_disposed) return;
            if (_decoder == IntPtr.Zero || _sampleRate != rate || _channels != ch)
            {
                ReleaseNative();
                QuadrumMediaNative.openuu_media_startup();
                _sampleRate = rate;
                _channels = ch;
                _decoder = QuadrumMediaNative.openuu_aac_decoder_create(rate, ch);
                _player = QuadrumMediaNative.openuu_waveout_create(rate, ch);
                if (_decoder == IntPtr.Zero || _player == IntPtr.Zero)
                {
                    ReleaseNative();
                    return;
                }
            }

            int samples;
            fixed (byte* pAac = packet.Data)
            fixed (short* pPcm = _pcmBuf)
            {
                samples = QuadrumMediaNative.openuu_aac_decoder_decode_pcm16(
                    _decoder, pAac, packet.Data.Length, packet.TimestampUs, pPcm, _pcmBuf.Length);
                if (samples > 0)
                {
                    QuadrumMediaNative.openuu_waveout_submit_pcm16(_player, pPcm, samples);
                }
            }
        }
    }

    private void ReleaseNative()
    {
        if (_player != IntPtr.Zero) { QuadrumMediaNative.openuu_waveout_destroy(_player); _player = IntPtr.Zero; }
        if (_decoder != IntPtr.Zero) { QuadrumMediaNative.openuu_aac_decoder_destroy(_decoder); _decoder = IntPtr.Zero; }
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        lock (_lock) ReleaseNative();
    }
}

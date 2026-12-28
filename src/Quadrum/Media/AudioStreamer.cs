// Adapted from onekb/OpenUU (MIT License, Copyright (c) 2026 onekb; see THIRD-PARTY-NOTICES.md).
using System.Diagnostics;
using Quadrum.Core;
using Quadrum.Core.Protocol;

namespace Quadrum.Media;

public enum AudioSource { ComputerSound, Microphone }

/// <summary>
/// Captures 48 kHz stereo audio, this PC's sound or its microphone, via <c>quadrum_media.dll</c> with a digital silence gate,
/// encodes to raw AAC-LC access units, and optionally mutes the host's physical speakers while streaming.
/// </summary>
public sealed class AudioStreamer(AudioSource source, Func<bool>? ownVoicePlays = null) : IDisposable
{
    private const int SampleRate = 48000;
    private const int Channels = 2;
    private const int FrameSamples = 1024;

    private CancellationTokenSource? _cts;
    private Task? _task;
    private volatile bool _muteHost;

    public Action<EncodedAudioPacket>? OnEncodedAudio { get; set; }
    public Action? OnFailed { get; set; }

    public void Start(bool muteHostSpeakers)
    {
        Stop();
        _muteHost = muteHostSpeakers;
        _cts = new CancellationTokenSource();
        var ct = _cts.Token;
        _task = Task.Factory.StartNew(() => RunLoop(ct), ct, TaskCreationOptions.LongRunning, TaskScheduler.Default);
    }

    public void SetMuteHost(bool mute) => _muteHost = mute;

    public void Stop()
    {
        if (_cts == null) return;
        _cts.Cancel();
        try { _task?.Wait(800); } catch { }
        _cts.Dispose();
        _cts = null;
        _task = null;
    }

    public void Dispose() => Stop();

    private IntPtr OpenCapture() => source == AudioSource.Microphone
        ? QuadrumMediaNative.openuu_wasapi_microphone_create()
        : QuadrumMediaNative.openuu_wasapi_loopback_create(_muteHost ? (byte)1 : (byte)0);

    private unsafe void RunLoop(CancellationToken ct)
    {
        QuadrumMediaNative.openuu_media_startup();
        IntPtr loopback = OpenCapture();
        IntPtr encoder = QuadrumMediaNative.openuu_aac_encoder_create(SampleRate, Channels, 128_000);
        if (loopback == IntPtr.Zero || encoder == IntPtr.Zero)
        {
            if (encoder != IntPtr.Zero) QuadrumMediaNative.openuu_aac_encoder_destroy(encoder);
            if (loopback != IntPtr.Zero) QuadrumMediaNative.openuu_wasapi_loopback_destroy(loopback);
            OnFailed?.Invoke();
            return;
        }

        short[] pcm = new short[FrameSamples * Channels];
        byte[] aacOut = new byte[8192];
        var sw = Stopwatch.StartNew();
        bool lastMute = _muteHost;

        try
        {
            while (!ct.IsCancellationRequested)
            {
                if (_muteHost != lastMute)
                {
                    lastMute = _muteHost;
                    QuadrumMediaNative.openuu_wasapi_loopback_set_mute_host(loopback, lastMute ? (byte)1 : (byte)0);
                }

                int readFrames;
                fixed (short* pPcm = pcm)
                {
                    readFrames = QuadrumMediaNative.openuu_wasapi_loopback_read_pcm16(loopback, pPcm, FrameSamples);
                }

                if (readFrames < 0)
                {
                    // Endpoint invalidated: recreate loopback cleanly
                    QuadrumMediaNative.openuu_wasapi_loopback_destroy(loopback);
                    if (ct.WaitHandle.WaitOne(250)) break;
                    loopback = OpenCapture();
                    if (loopback == IntPtr.Zero)
                    {
                        OnFailed?.Invoke();
                        break;
                    }
                    continue;
                }

                if (readFrames == 0)
                {
                    if (ct.WaitHandle.WaitOne(10)) break;
                    continue;
                }

                // Windows 10 cannot leave Quadrum's own sound out, and the person who talks must not hear it come back
                if (ownVoicePlays?.Invoke() == true && QuadrumMediaNative.openuu_wasapi_loopback_excludes_own_process(loopback) == 0)
                    continue;

                // Digital silence gate so idle hosts send zero audio traffic
                int totalSamples = readFrames * Channels;
                bool hasSignal = false;
                for (int i = 0; i < totalSamples; i += 4)
                {
                    if (Math.Abs(pcm[i]) > 12) { hasSignal = true; break; }
                }
                if (!hasSignal) continue;

                ulong ptsUs = (ulong)(sw.ElapsedTicks * 1_000_000.0 / Stopwatch.Frequency);
                int aacBytes;
                fixed (short* pPcm = pcm)
                fixed (byte* pAac = aacOut)
                {
                    aacBytes = QuadrumMediaNative.openuu_aac_encoder_encode_pcm16(
                        encoder, pPcm, readFrames, ptsUs, pAac, aacOut.Length);
                }

                if (aacBytes > 0)
                {
                    byte[] copy = new byte[aacBytes];
                    Buffer.BlockCopy(aacOut, 0, copy, 0, aacBytes);
                    OnEncodedAudio?.Invoke(new EncodedAudioPacket
                    {
                        Channels = Channels,
                        SampleRate = SampleRate,
                        TimestampUs = ptsUs,
                        Data = copy,
                    });
                }
            }
        }
        finally
        {
            QuadrumMediaNative.openuu_aac_encoder_destroy(encoder);
            if (loopback != IntPtr.Zero) QuadrumMediaNative.openuu_wasapi_loopback_destroy(loopback);
        }
    }
}

using System.Runtime.InteropServices;

namespace Quadrum.Core;

/// <summary>
/// P/Invoke bindings for <c>quadrum_media.dll</c> (compiled from onekb/OpenUU's MIT <c>openuu_win_media.cpp</c>).
/// Provides Media Foundation H.264/HEVC encode &amp; decode, DXGI/GDI desktop capture, PrintWindow single-HWND
/// capture, WASAPI loopback + host mute, AAC-LC audio, and input-desktop helpers with zero external dependencies.
/// </summary>
public static unsafe class QuadrumMediaNative
{
    public const string MediaDll = "quadrum_media";

    [DllImport(MediaDll, CallingConvention = CallingConvention.Cdecl)]
    public static extern int openuu_media_startup();

    [DllImport(MediaDll, CallingConvention = CallingConvention.Cdecl)]
    public static extern IntPtr openuu_encoder_create(
        int width,
        int height,
        int fps,
        int bitrateBps,
        byte preferredCodec,
        out byte actualCodec,
        out byte isHw);

    [DllImport(MediaDll, CallingConvention = CallingConvention.Cdecl)]
    public static extern void openuu_encoder_destroy(IntPtr enc);

    [DllImport(MediaDll, CallingConvention = CallingConvention.Cdecl)]
    public static extern void openuu_encoder_force_keyframe(IntPtr enc);

    [DllImport(MediaDll, CallingConvention = CallingConvention.Cdecl)]
    public static extern int openuu_encoder_set_bitrate(IntPtr enc, int bitrateBps, int fps);

    [DllImport(MediaDll, CallingConvention = CallingConvention.Cdecl)]
    public static extern int openuu_encoder_encode_bgra(
        IntPtr enc,
        byte* bgraData,
        int bgraStride,
        ulong timestampUs,
        byte* outBuf,
        int outBufCapacity,
        out byte isKeyframe);

    [DllImport(MediaDll, CallingConvention = CallingConvention.Cdecl)]
    public static extern IntPtr openuu_decoder_create(byte codec);

    [DllImport(MediaDll, CallingConvention = CallingConvention.Cdecl)]
    public static extern void openuu_decoder_destroy(IntPtr dec);

    [DllImport(MediaDll, CallingConvention = CallingConvention.Cdecl)]
    public static extern int openuu_decoder_decode_annexb(
        IntPtr dec,
        byte* annexbData,
        int annexbLen,
        ulong timestampUs,
        byte* outBgra,
        int outBgraStride,
        int outCapacity,
        out int outWidth,
        out int outHeight);

    [DllImport(MediaDll, CallingConvention = CallingConvention.Cdecl)]
    public static extern int openuu_decoder_copy_last_bgra(
        IntPtr dec,
        byte* outBgra,
        int outBgraStride,
        int outCapacity);

    [DllImport(MediaDll, CallingConvention = CallingConvention.Cdecl)]
    public static extern int openuu_capture_hwnd_bgra(
        IntPtr hwnd,
        int dstWidth,
        int dstHeight,
        byte* outBgra,
        int outStride,
        out ulong frameHash);

    [DllImport(MediaDll, CallingConvention = CallingConvention.Cdecl)]
    public static extern IntPtr openuu_dxgi_capturer_create(int screen, out int screenW, out int screenH);

    [DllImport(MediaDll, CallingConvention = CallingConvention.Cdecl)]
    public static extern void openuu_dxgi_capturer_destroy(IntPtr cap);

    [DllImport(MediaDll, CallingConvention = CallingConvention.Cdecl)]
    public static extern int openuu_dxgi_capturer_grab_bgra(
        IntPtr cap,
        int dstWidth,
        int dstHeight,
        byte* outBgra,
        int outStride,
        out ulong frameHash);

    [DllImport(MediaDll, CallingConvention = CallingConvention.Cdecl)]
    public static extern int openuu_get_input_desktop_state(byte* outNameUtf8, int nameCap);

    [DllImport(MediaDll, CallingConvention = CallingConvention.Cdecl)]
    public static extern int openuu_sync_thread_to_input_desktop(byte* outNameUtf8, int nameCap);

    // Remote Audio (AAC-LC + WASAPI Loopback + Host Auto-Mute + WaveOut)

    [DllImport(MediaDll, CallingConvention = CallingConvention.Cdecl)]
    public static extern IntPtr openuu_aac_encoder_create(int sampleRate, int channels, int bitrateBps);

    [DllImport(MediaDll, CallingConvention = CallingConvention.Cdecl)]
    public static extern void openuu_aac_encoder_destroy(IntPtr enc);

    [DllImport(MediaDll, CallingConvention = CallingConvention.Cdecl)]
    public static extern int openuu_aac_encoder_encode_pcm16(
        IntPtr enc,
        short* pcmSamples,
        int frameCount,
        ulong timestampUs,
        byte* outAac,
        int outCapacity);

    [DllImport(MediaDll, CallingConvention = CallingConvention.Cdecl)]
    public static extern IntPtr openuu_aac_decoder_create(int sampleRate, int channels);

    [DllImport(MediaDll, CallingConvention = CallingConvention.Cdecl)]
    public static extern void openuu_aac_decoder_destroy(IntPtr dec);

    [DllImport(MediaDll, CallingConvention = CallingConvention.Cdecl)]
    public static extern int openuu_aac_decoder_decode_pcm16(
        IntPtr dec,
        byte* aacData,
        int aacLen,
        ulong timestampUs,
        short* outPcm16,
        int maxSamples);

    [DllImport(MediaDll, CallingConvention = CallingConvention.Cdecl)]
    public static extern IntPtr openuu_wasapi_loopback_create(byte muteHostSpeakers);

    [DllImport(MediaDll, CallingConvention = CallingConvention.Cdecl)]
    public static extern byte openuu_wasapi_loopback_excludes_own_process(IntPtr cap);

    [DllImport(MediaDll, CallingConvention = CallingConvention.Cdecl)]
    public static extern IntPtr openuu_wasapi_microphone_create();

    [DllImport(MediaDll, CallingConvention = CallingConvention.Cdecl)]
    public static extern void openuu_wasapi_loopback_set_mute_host(IntPtr cap, byte muteHostSpeakers);

    [DllImport(MediaDll, CallingConvention = CallingConvention.Cdecl)]
    public static extern int openuu_wasapi_loopback_read_pcm16(IntPtr cap, short* outPcm16, int maxFrames);

    [DllImport(MediaDll, CallingConvention = CallingConvention.Cdecl)]
    public static extern void openuu_wasapi_loopback_destroy(IntPtr cap);

    [DllImport(MediaDll, CallingConvention = CallingConvention.Cdecl)]
    public static extern IntPtr openuu_waveout_create(int sampleRate, int channels);

    [DllImport(MediaDll, CallingConvention = CallingConvention.Cdecl)]
    public static extern int openuu_waveout_submit_pcm16(IntPtr player, short* pcmSamples, int sampleCount);

    [DllImport(MediaDll, CallingConvention = CallingConvention.Cdecl)]
    public static extern void openuu_waveout_reset(IntPtr player);

    [DllImport(MediaDll, CallingConvention = CallingConvention.Cdecl)]
    public static extern void openuu_waveout_destroy(IntPtr player);
}

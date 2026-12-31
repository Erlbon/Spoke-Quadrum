using System.Runtime.InteropServices;

namespace Quadrum.Media;

/// <summary>
/// Mutes what this one Quadrum plays, or what it records, in Windows' own mixer: the Remote Desktop control has no switch
/// for it. Other programs and other Quadrum windows keep their sound.
/// </summary>
internal sealed class OwnSound : IDisposable, OwnSound.IMMNotificationClient
{
    internal enum Flow { Playback, Microphone }

    private readonly Flow _flow;
    private readonly IMMDeviceEnumerator _devices = (IMMDeviceEnumerator)Activator.CreateInstance(
        Type.GetTypeFromCLSID(new Guid("BCDE0395-E52F-467C-8E3D-C4579291692E"))!)!;
    private volatile bool _muted;

    public OwnSound(Flow flow)
    {
        _flow = flow;
        _devices.RegisterEndpointNotificationCallback(this);
        Apply(); // Windows remembers a mute for the program, so another window's may still be there
    }

    public bool Muted
    {
        get => _muted;
        set
        {
            _muted = value;
            Apply();
        }
    }

    /// <summary>False when this PC has no such device.</summary>
    public bool Apply()
    {
        if (Volume() is not { } volume) return false;
        Guid context = Guid.Empty;
        volume.SetMute(_muted, ref context);
        return true;
    }

    /// <summary>What Windows' mixer says now; null when this PC has no such device.</summary>
    internal bool? MutedInWindows() => Volume() is { } volume && volume.GetMute(out bool muted) >= 0 ? muted : null;

    private ISimpleAudioVolume? Volume()
    {
        if (_devices.GetDefaultAudioEndpoint((int)_flow, 0, out IMMDevice device) < 0) return null;
        Guid managerId = typeof(IAudioSessionManager).GUID;
        if (device.Activate(ref managerId, 23, IntPtr.Zero, out object manager) < 0) return null; // 23 = CLSCTX_ALL
        return ((IAudioSessionManager)manager).GetSimpleAudioVolume(IntPtr.Zero, 0, out var volume) < 0 ? null : volume;
    }

    // The sound moves along to a new default device, such as headphones, where it is not muted yet.
    // Windows waits for this call to end, so the work goes to another thread.
    void IMMNotificationClient.OnDefaultDeviceChanged(int flow, int role, string? id)
    {
        if (flow == (int)_flow) Task.Run(Apply);
    }

    void IMMNotificationClient.OnDeviceStateChanged(string id, uint state) { }
    void IMMNotificationClient.OnDeviceAdded(string id) { }
    void IMMNotificationClient.OnDeviceRemoved(string id) { }
    void IMMNotificationClient.OnPropertyValueChanged(string id, PropertyKey key) { }

    public void Dispose()
    {
        _devices.UnregisterEndpointNotificationCallback(this);
        Muted = false;
    }

    [ComImport, Guid("A95664D2-9614-4F35-A746-DE8DB63617E6"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IMMDeviceEnumerator
    {
        [PreserveSig] int EnumAudioEndpoints(int flow, uint states, out IntPtr devices);
        [PreserveSig] int GetDefaultAudioEndpoint(int flow, int role, out IMMDevice device);
        [PreserveSig] int GetDevice([MarshalAs(UnmanagedType.LPWStr)] string id, out IMMDevice device);
        [PreserveSig] int RegisterEndpointNotificationCallback(IMMNotificationClient client);
        [PreserveSig] int UnregisterEndpointNotificationCallback(IMMNotificationClient client);
    }

    [ComImport, Guid("D666063F-1587-4E43-81F1-B948E807363F"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IMMDevice
    {
        [PreserveSig] int Activate(ref Guid id, uint context, IntPtr parameters, [MarshalAs(UnmanagedType.IUnknown)] out object instance);
    }

    [ComImport, Guid("BFA971F1-4D5E-40BB-935E-967039BFBEE4"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IAudioSessionManager
    {
        [PreserveSig] int GetAudioSessionControl(IntPtr session, uint flags, out IntPtr control);
        [PreserveSig] int GetSimpleAudioVolume(IntPtr session, uint flags, out ISimpleAudioVolume volume);
    }

    [ComImport, Guid("87CE5498-68D6-44E5-9215-6DA47EF883D8"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface ISimpleAudioVolume
    {
        [PreserveSig] int SetMasterVolume(float level, ref Guid context);
        [PreserveSig] int GetMasterVolume(out float level);
        [PreserveSig] int SetMute([MarshalAs(UnmanagedType.Bool)] bool muted, ref Guid context);
        [PreserveSig] int GetMute([MarshalAs(UnmanagedType.Bool)] out bool muted);
    }

    [ComImport, Guid("7991EEC9-7E89-4D85-8390-6C703CEC60C0"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    internal interface IMMNotificationClient
    {
        void OnDeviceStateChanged([MarshalAs(UnmanagedType.LPWStr)] string id, uint state);
        void OnDeviceAdded([MarshalAs(UnmanagedType.LPWStr)] string id);
        void OnDeviceRemoved([MarshalAs(UnmanagedType.LPWStr)] string id);
        void OnDefaultDeviceChanged(int flow, int role, [MarshalAs(UnmanagedType.LPWStr)] string? id);
        void OnPropertyValueChanged([MarshalAs(UnmanagedType.LPWStr)] string id, PropertyKey key);
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct PropertyKey
    {
        public Guid Format;
        public uint Id;
    }
}

namespace Quadrum.Core;

/// <summary>
/// Per-computer device redirection choices (Roda card 2562A).
/// Defaults: clipboard and audio playback ON; microphone, camera, drives, printers, smart cards and USB OFF.
/// </summary>
public sealed class DeviceRedirectionOptions
{
    public bool Clipboard { get; set; } = true;
    public bool AudioPlayback { get; set; } = true;
    public bool Microphone { get; set; }
    public bool Camera { get; set; }
    public bool Printers { get; set; }
    public bool SmartCards { get; set; }
    public bool Usb { get; set; }
    public List<string> Drives { get; set; } = [];
}

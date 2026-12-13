# Spoke-Quadrum

Remote desktop and virtual machine viewer Spoke for Roda (`Quadrum.exe`).

Each remote session runs in its own `Quadrum.exe` process (Roda card 2560A), styled with Roda's Metal Light and Dark themes (45° cut corners, double-line ornament, raised pressable buttons).

## Slice 1 (cards 2910A–2915A)

- **VNC live sessions** (`MarcusW.VncClient`, MIT) for QEMU consoles (2633A) and VNC computers (2579A).
- **OpenUU native media core** (`quadrum_media.dll`, MIT, zero external dependencies) + `VideoDisplayRenderer` (H.264/HEVC Media Foundation decode into a WPF `WriteableBitmap`), verified with a local capture-encode-decode loopback driver.
- **Roda viewer chrome** (2913A): 28 px top strip in windowed mode that auto-tucks in full screen (`Ctrl+Alt+Home` or top borderline, 2564A), single-app seamless badge + `AppUserModelID` mode (2914A), and 2-minute quiet reconnect overlay over the dimmed last frame (2915A, 2565A).
- **Zero phone-home** (2912A): no hardcoded public relays, coordination servers, or external STUN endpoints.

## Build

```powershell
# 1. Compile quadrum_media.dll (x64, requires MSVC Build Tools or LLVM-MinGW)
.\native\build-native.ps1

# 2. Build and test
dotnet test

# 3. Package a Spoke release zip + SHA256SUMS
.\pack.ps1
```

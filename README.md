# Spoke-Quadrum

Remote desktop and virtual machine viewer Spoke for Roda (`Quadrum.exe`).

Each remote session runs in its own `Quadrum.exe` process (Roda card 2560A), styled with Roda's Metal Light and Dark themes (45° cut corners, double-line ornament, raised pressable buttons).

## Slice 1 (cards 2910A–2915A)

- **VNC live sessions** (`MarcusW.VncClient`, MIT) for QEMU consoles (2633A) and VNC computers (2579A).
- **OpenUU native media core** (`quadrum_media.dll`, MIT, zero external dependencies) + `VideoDisplayRenderer` (H.264/HEVC Media Foundation decode into a WPF `WriteableBitmap`), verified with a local capture-encode-decode loopback driver.
- **Roda viewer chrome** (2913A): 28 px top strip in windowed mode that auto-tucks in full screen (`Ctrl+Alt+Home` or top borderline, 2564A), single-app seamless badge + `AppUserModelID` mode (2914A), and 2-minute quiet reconnect overlay over the dimmed last frame (2915A, 2565A).
- **Zero phone-home** (2912A): no hardcoded public relays, coordination servers, or external STUN endpoints.

## Slice 2 (cards 2561A, 2562A, 2566A, 2575D, 2910A, 2911A, 2912A)

- **Native RDP viewer** (`--protocol rdp`, `Devolutions.MsRdpEx`, MIT): embeds Windows' RDP ActiveX control directly inside the Roda chrome bar without hooking `mstsc.exe` (2561A), uses NLA when the server supports it and warns when the server's identity can't be verified (2566A), applies per-computer device redirection choices (2562A), dynamically resizes the remote desktop on window/DPI changes (2563A), and forwards Windows keys only in full screen (2564A).
- **LAN / Tailscale Quadrum host & viewer** (`--protocol quadrum` / `--host-mode`): direct TLS transport (1.3, or 1.2 when either computer runs Windows 10) with channel-bound HMAC-SHA256 PIN auth, persisted SHA-256 certificate trust store (`trusted-hosts.json` in `--config-dir`, by default `%LOCALAPPDATA%\Spoke-Quadrum`) with a red changed-certificate warning dialog (2566A), DXGI full-desktop & `PrintWindow` single-app seamless streaming (`Apps ▾`), and 48 kHz WASAPI loopback AAC-LC audio (`Audio: On / Muted`).
- **Session-0 Windows Service** (`--install-service`, `--start-service`, `--stop-service`, `--uninstall-service`, `--service`, `--service-host`): MIT port of OpenUU's `NT AUTHORITY\SYSTEM` supervisor for unattended lock-screen (`Winlogon`), UAC secure desktop, and `SendSAS` (`Ctrl+Alt+Del`) support on Windows Home hosts (2575D, 2911A). Installs only from a folder directly in Program Files. Uninstalling also deletes its PIN, certificate and logs, and puts back the Windows `Ctrl+Alt+Del` policy it changed.

## Slice 3 (cards 2563A, 2567A, 2578A, 2912A)

- **Multi-screen display & live cross-DPI resize** (`2563A`): `--screens this|all|<indices>` spans chosen monitors in full screen, configures `UseMultimon`/`SelectedMonitors` on RDP, and follows monitor DPI changes immediately via `OnDpiChanged`.
- **RD Gateway support** (`2567A`): `--rd-gateway <host>` / `--rd-gateway-user <user>` (or via Roda's session JSON) configures `TransportSettings2` on the native RDP control.
- **Opt-in zero-install LAN browser viewer** (`2578A`, `2912A`): `--web-port <port>` or the opt-in checkbox in `--host-mode` serves a self-contained HTML5 + WebCodecs H.264 viewer over HTTPS on LAN/Tailscale (the browser warns about the self-signed certificate, so compare its SHA-256 fingerprint with the one in the host window; off by default, zero external URLs or admin rights required).

## Build

```powershell
# 1. Compile quadrum_media.dll (x64, requires MSVC Build Tools or LLVM-MinGW)
.\native\build-native.ps1

# 2. Build and test
dotnet test

# 3. Package a Spoke release zip + SHA256SUMS
.\pack.ps1
```

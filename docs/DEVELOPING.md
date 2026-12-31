# Spoke-Quadrum for developers

Back to the [README](../README.md).

## Build

```powershell
git submodule update --init   # Roda-Look, the box Roda and its Spokes share

# 1. Compile quadrum_media.dll (x64, needs MSVC Build Tools or LLVM-MinGW)
.\native\build-native.ps1

# 2. Compile ironrdpax.dll, IronRDP's Remote Desktop control (needs Rust, and the C++ tools with CMake)
.\native\build-ironrdp.ps1

# 3. Build and test
dotnet test

# 4. Make a release zip and SHA256SUMS
.\pack.ps1
```

The tests need Windows, because they use WPF.

## Make a release

1. Set the version in `Directory.Build.props`.
2. Write the release notes in `docs/release-notes/<version>.md`.
3. Open a pull request. GitHub tests, packs and starts the program on Windows.
4. Merge it. GitHub does the same again and then publishes the release. If a test fails, it publishes nothing.

## The parts

Each remote session runs in its own `Quadrum.exe` process. Its look is Roda's Metal Light and Dark themes: corners cut at
45 degrees, a double-line ornament, and raised buttons.

| Part | How it works |
|---|---|
| VNC | `MarcusW.VncClient` (MIT), for QEMU consoles and VNC computers |
| Media core | `quadrum_media.dll` from OpenUU (MIT, no external dependencies) and `VideoDisplayRenderer`. Media Foundation decodes H.264 and HEVC into a WPF `WriteableBitmap`. A local loopback driver that captures, encodes and decodes verifies it |
| Window | A strip of 28 px that hides in full screen. In single-app mode there is a badge and an `AppUserModelID` of its own. A quiet reconnect of 2 minutes shows over the dimmed last frame |
| RDP | `ironrdpax.dll`, the Remote Desktop control of IronRDP (MIT or Apache-2.0), in place of the one in Windows. It answers to the same calls, and `Devolutions.MsRdpEx` (MIT) has their definitions. Nothing is registered in Windows |
| Quadrum host and viewer | Direct TLS, version 1.3, or 1.2 when either computer runs Windows 10 |
| Sound | 48 kHz WASAPI loopback, sent as AAC-LC |
| Voice | The microphone of each side, in the same format, in frames of its own (`0x04`). Older versions ignore them. Windows 11 leaves Quadrum's own sound out of the loopback, so that nobody hears their own voice come back. Where Windows cannot do that, the sound of the PC pauses while the other person talks |
| Browser viewer | One HTML5 page with WebCodecs H.264 over HTTPS, with no external URLs and no administrator rights |
| Service | An MIT port of OpenUU's supervisor, which runs as `NT AUTHORITY\SYSTEM` |
| Who is connected | Whoever shares this PC answers on a named pipe, `Spoke-Quadrum-sharing-<Windows session>`, with `-service` after it for the service. Only programs in that Windows session can ask, never one on the network. A question is `list`, `show` or `disconnect <id>`, and the answer is one line of JSON (`SharingPipe`). Roda shows it in its Machines panel |
| Terminals | `ssh.exe` and `wsl.exe` in the terminal of `Roda.TerminalCore` |

## Design rules

- **No contact with the maker or others.** There are no public relays, coordination servers or external STUN servers in the code.
- **Nothing needs another client first.** A host takes the Windows users of its PC (`NegotiateAuthentication`), so there is no PIN
  to fetch. Users without a password are refused, as Windows does.
- **The sign-in is bound to the certificate.** The proof carries the endpoint channel binding of the TLS connection that the
  viewer sees, and the host requires it. A proof made for another certificate fails.
- **The browser viewer cannot sign in.** A page has no such proof, so a person at the PC lets it in. A computer in between also
  controls the page itself: only the certificate check of the browser protects that connection.
- **The first answer to a viewer up to 0.1.9.2 still has a nonce.** Without it that viewer gives up before anyone can let it in.
- **A trusted computer is remembered by its SHA-256 fingerprint.** A changed certificate shows a red warning.
- **Capture.** A screen comes through DXGI (a turned one through GDI), and a single window through `PrintWindow`.
- **No passwords in a session file or on the command line.** Only Windows' Credential Manager keeps one, for RDP, and only when
  the user ticks "Remember me".

## RDP details

- It uses NLA when the server supports it, and warns when the identity of the server cannot be verified.
- It applies the choices for device redirection of each computer.
- It resizes the remote desktop when the window or the DPI changes. `OnDpiChanged` follows a change of monitor at once.
- It forwards Windows keys only in full screen, through Quadrum's own keyboard hook.
- The control has no mute, so the sound and microphone buttons mute Quadrum's own process in Windows' volume mixer (`OwnSound`).
  It offers a microphone only when it connects, so sharing one in an open session connects again.
- IronRDP never remembers a password, so Quadrum asks for it in Windows' own box. It saves the password after the other
  computer has accepted it, as `Spoke-Quadrum:<user>@<host>:<port>`, and removes it when the computer refuses it.
- IronRDP is built from source with `native/ironrdp-easy-print.patch`. Without it, files printed on the other computer are empty,
  and there is no sound when drives, printers and smart cards are all off: Windows sends sound only to a client that announces
  device redirection (RDPDR).
- `--screens` sets `UseMultimon` and `SelectedMonitors`.
- `--rd-gateway` sets `TransportSettings2`. Roda's session JSON can do the same.

## The service

The service lets the host show the lock screen (`Winlogon`) and the UAC secure desktop, and use `SendSAS` for
Ctrl+Alt+Del. This also works on Windows Home. It installs only from a folder directly in Program Files.

The options are `--install-service`, `--start-service`, `--stop-service` and `--uninstall-service`. The service itself uses
`--service`, `--service-host` and `--service-events`.

[Share this PC](SHARE-THIS-PC.md#share-all-the-time-with-a-windows-service) says what the service changes in Windows.

## Options for Roda

| Option | For |
|---|---|
| `--machine-id` | Roda's id of the computer |
| `--machine-badge`, `--aumid` | The badge and the `AppUserModelID` in single-app mode |
| `--parent-pid`, `--hwnd` | The process and the window that started Quadrum |
| `--protocol loopback` | The local test of the media core |

The other options are in [Connect to another computer](CONNECT.md#all-the-options).

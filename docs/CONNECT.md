# Connect to another computer

Back to the [README](../README.md).

Roda starts Quadrum with the right settings. On this page you see how to do the same without Roda, and what each kind of
session does with your data.

## Start a session

Open `Quadrum.exe`. Type the name or address of the other computer, choose the kind of connection, and press **Connect**. If it
does not use the usual port, type the port after a colon, for example `Work-PC:3390`.

Quadrum keeps the computers that you open there under **Used before**: the name, the kind and the user name, but never a
password. For Remote Desktop it also keeps what the computer gets from your PC. Press one to connect again, **Change** to
change that first, or **Remove** to take it out. The list is in the file `used-computers.json`; see [the files on this PC](SHARE-THIS-PC.md#the-files-on-this-pc).

You can also use commands. Open a terminal in the folder of `Quadrum.exe`. These are examples:

```powershell
.\Quadrum.exe --protocol rdp     --host 192.168.1.20
.\Quadrum.exe --protocol vnc     --host 192.168.1.21
.\Quadrum.exe --protocol quadrum --host 192.168.1.22
.\Quadrum.exe --protocol ssh     --host server --user anna
.\Quadrum.exe --protocol wsl     --distro Ubuntu
```

| Protocol | Port, if you do not give one | Is the connection encrypted? |
|---|---|---|
| `rdp` | 3389 | Yes |
| `vnc` | 5900 | **No** |
| `quadrum` | 39481 | Yes, with TLS |
| `ssh` | 22 | Yes |
| `wsl` | None: it stays on your PC | Not needed |

## In the session window

The buttons are in the strip at the top. Hold the mouse on a button to see its name.

| Button | What it does |
|---|---|
| **Switch remote app or desktop** | Shows one window of the other computer, or its full desktop. If it has more than one screen, choose one of them: they are numbered from left to right. Only for `quadrum` |
| **Microphone** | For `quadrum`: talk with the person at the other computer, see [Talk while you help](#talk-while-you-help). For `rdp`: programs there can hear you, see [Your microphone in Remote Desktop](#your-microphone-in-remote-desktop) |
| **Sound** | Turns the sound of the other computer on or off, for `quadrum` and `rdp`. Other sessions and programs keep their sound |
| **Copy** and **Paste** | Copy and paste text in a terminal. **Ctrl+Shift+C** and **Ctrl+Shift+V** do the same |
| **Send keys** | Sends keys that Windows keeps for itself, for example Ctrl + Alt + Del. For `quadrum`, Ctrl + Alt + Del works only when the other computer shares with the [service](SHARE-THIS-PC.md#share-all-the-time-with-a-windows-service) |
| **Scale** | Fits the picture to the window, or shows it in its actual size. A picture larger than the window then gets scroll bars |
| **Minimise** | Puts the window away. The session goes on |
| **Maximise** | Makes the window as large as it can be with the bars of your own desktop still in sight. Press again to go back |
| **Full screen** | Fills the screen. The Windows keys then go to the other computer |
| **About Quadrum** | Shows what Quadrum is, its version, and a button to send feedback |
| **Disconnect** | Closes the session |

Move the mouse to the top edge, or press **Ctrl+Alt+Home**, to see the strip in full screen.

You can also use the strip without a mouse, in a window and in full screen. Press **Ctrl+Alt+Home**, choose a button with **Tab**
or the arrow keys, and press **Space** or **Enter**. **Esc** takes you back to the other computer.

If the connection stops, the last picture stays and goes dark. Quadrum tries again for 2 minutes. Press
**Reconnect now** to try at once, or **Stop** to give up.

### Sign in, or ask to be let in

In a `quadrum` session, Quadrum asks for a user name and password of the other computer.

- **Connect** signs you in with them, as when you sit at that computer. If someone is there, they are told and can say no. You see
  the seconds count down, and get control after 5 seconds if nobody presses anything.
- **Ask to be let in** needs no password. Someone at the other computer has 30 seconds to let you in, and you see them count
  down. This button is not there when the computer is shared by its Windows service, because nobody is asked then.

If you do not get in, Quadrum tells you why. Press **Reconnect now** to try again. The person there sees the name of your
computer and its address.

**View only** in the strip means that they let you look, but not use the mouse and keyboard. They can change this at any
time. If they end your connection, they have to let you in again before you can come back.

If the other computer has Quadrum 0.1.9.2 or older, Quadrum asks for the PIN from its window instead.

### Talk while you help

In a `quadrum` session you can talk with the person at the other computer. The microphone button shows when that computer
is shared [from a window](SHARE-THIS-PC.md#share-while-a-window-is-open) and both computers have a Quadrum with voice.

- Hold the button, or hold the right Ctrl key, to talk. Let go to stop.
- Click the button briefly to leave the microphone on. Click again to turn it off.

The button is green while your microphone is on. In full screen, a sign at the top shows who is talking. The other person
turns on their own microphone. You cannot do it for them.

The right Ctrl key does not go to the other computer in these sessions. Use the left one there.

If the other computer runs Windows 10, you may not hear its sound while you talk. Use headphones if you hear an echo.

### Your microphone in Remote Desktop

Programs on the other computer can use your microphone, for example for a meeting. It is off until you share it.

- If you did not share it, press the microphone button. Quadrum asks, and then connects again with the microphone. Your
  programs there stay open. This is for this session only.
- To share it each time, tick **Microphone** before you connect, or in Roda.

The button is green while programs there can hear you. Click it to turn the microphone off or on, or hold it to talk. The right
Ctrl key goes to the other computer in these sessions.

## Make sure that it is the right computer

### Quadrum

The first time you connect, Quadrum shows the fingerprint of the other computer. The other computer shows the same
fingerprint in its host window.

> [!WARNING]
> Compare the two fingerprints before you press **Trust this computer**. If they are not the same, press **Cancel**: another
> computer can be between you and the right one. It can then show you a false screen and read what you type. The sign-in
> does not protect you against this.

Quadrum saves your answer in the file `trusted-hosts.json`. It then connects without this question.

If the fingerprint changes later, a red warning opens. This occurs when Windows or Quadrum was installed again, or when
someone intercepts the connection. Press **Trust the new one** only when you know the reason and the new fingerprint is
correct. To forget all the computers you trusted, delete `trusted-hosts.json` while no Quadrum session is open.

[The files on this PC](SHARE-THIS-PC.md#the-files-on-this-pc) says where the file is. With `--config-dir`, it is in the folder that you give.

### Remote Desktop (RDP)

Quadrum warns you when it cannot verify the other computer. You can continue after the warning. Continue only on a network
that you trust. Quadrum uses Network Level Authentication when the server has it, but it also connects to servers without it.

### VNC

> [!WARNING]
> Use VNC only on a network that you trust, or through a VPN. The session is not encrypted, and VNC does not prove which
> computer answers. Others on the network can see the screen and what you type.

### SSH

Quadrum starts the `ssh.exe` of Windows. The check of the other computer, the keys and the settings are those of `ssh.exe`,
in the folder `.ssh` of your user profile.

## Where your passwords are

| Session | What happens to the password |
|---|---|
| VNC password, Quadrum password | Quadrum asks for it and keeps it in memory for the session. It does not save it |
| RDP | Quadrum asks for it in the password window of Windows. If you tick "Remember me", Windows keeps it in its Credential Manager, under a name that starts with `Spoke-Quadrum:`. If the other computer refuses it, Quadrum removes it and asks again |
| SSH | `ssh.exe` asks for it in the terminal. Quadrum does not save it |

There is no option for a password on the command line. Other programs on your PC can read a command line.

## What the other computer gets from yours

This is for RDP sessions, and the clipboard also for [Quadrum and VNC sessions](#the-clipboard-in-quadrum-and-vnc-sessions). These are the settings if you change nothing:

| Part of your PC | Shared? | What the other computer can do with it |
|---|---|---|
| Clipboard | **Yes** | Read what you copy, and put things on your clipboard |
| Sound | **Yes** | Play its sound on your PC |
| Microphone and camera | No | Hear and see you |
| Printers | No | Print on your printers |
| Smart cards and USB devices | No | Use them |
| Drives | No | Read, change and delete files on each drive that you share |

> [!WARNING]
> Share a drive only with a computer that you trust. A program or a person there can read, change and delete your files, with
> the same rights as you. Quadrum keeps no copy, so you need a backup of your own.

> [!WARNING]
> Do not leave a password on your clipboard when you connect to a computer that you do not trust. The other computer can read
> your clipboard, and Quadrum does not ask you first. To replace the password, copy another text before you connect.

You change these settings for each computer: with the ticks in the start window, or in Roda. With a command, use `--share` and
name all that the computer gets, for example `--share clipboard,sound,microphone,C:`. The start window and `--share` have no
choice for USB devices.

VNC, Quadrum and terminal sessions share no drives, printers or devices. A Quadrum session sends your microphone only
while you [talk](#talk-while-you-help).

### The mouse pointer in a Quadrum session

Your pointer takes the shape it has on the other computer, for example the text bar or the resize arrows. When the person there
moves the mouse, you see their pointer in the picture. It goes away when you move yours. While you can only look, yours stays an
arrow.

### The clipboard in Quadrum and VNC sessions

What you copy on one computer can be pasted on the other. There is nothing to press.

| Session | At the start | What goes over |
|---|---|---|
| Quadrum | On | Text without its formatting, pictures, and files and folders |
| VNC | Off | Text only. Letters that Western European languages do not have, and signs such as €, become a question mark |

- When you connect, what is on your clipboard replaces what is on the clipboard there. After that, the last copy counts.
- In a Quadrum session both computers must share it. The person there can switch it off at any time, and you get nothing of it
  while you can only look.
- Both need a Quadrum that knows this. With version 0.1.9.2 or older on one side, the clipboard is not shared.
- Text or a picture of more than 64 MB is not sent. Files can have any size.
- Files go over when you paste them, not when you copy them. Stay connected until they are pasted, and leave the files where
  they are. You can copy up to 100,000 files and folders at a time.
- A password manager can mark what it copies, so that it stays out of the clipboard history of Windows. Quadrum keeps that mark.

> [!WARNING]
> VNC is not encrypted. Someone on the network between the two computers can then read what you copy. Share the clipboard only on
> a network that you trust, or through a VPN. That is why it is off.

You switch it on or off in Roda, for each computer. In the session file these are `devices.clipboard` and `devices.vncClipboard`.

## All the options

| Option | What it does |
|---|---|
| `--protocol <name>` | `rdp`, `vnc`, `quadrum`, `ssh` or `wsl`. Without it: `vnc` |
| `--host <name>` | The name or address of the other computer |
| `--port <number>` | The port |
| `--user <name>` | The user name. `--username` is the same |
| `--title <text>` | The title of the window |
| `--theme <name>` | `metal-light` or `dark` |
| `--scale <name>` | `fit` or `actual` |
| `--fullscreen` | Starts in full screen |
| `--share <what>` | What an RDP computer gets from your PC: `none`, or names from `clipboard`, `sound`, `microphone`, `camera`, `printers`, `smart-cards` and drives such as `C:`, with commas between them |
| `--screens <which>` | The screens for full screen: `this`, `all`, or numbers such as `0,2` |
| `--single-app` | Shows one window of the other computer, as if it were a program on your PC |
| `--window-id <number>` | Which window to show |
| `--rd-gateway <name>` | The RD Gateway for an RDP session |
| `--rd-gateway-user <name>` | The user name for that gateway |
| `--ssh-jump <name>` | An SSH server to go through. `--jump-host` is the same |
| `--distro <name>` | The Linux in WSL. `--wsl-distro` is the same |
| `--workdir <folder>` | The folder where the terminal starts. `--cwd` is the same |
| `--config-dir <folder>` | The folder for the settings of Quadrum |
| `--session-file <file>` | Reads the options from a JSON file |
| `--delete-session-file` | Deletes that JSON file after Quadrum has read it. Quadrum cannot get it back |

[Share this PC](SHARE-THIS-PC.md) has the options for the other direction. The options that only Roda uses are in
[Quadrum for developers](DEVELOPING.md#options-for-roda).

## Exit codes

| Code | Meaning |
|---|---|
| 0 | The session ended as usual |
| 1 | An option is wrong |
| 2 | The connection stopped and did not come back |
| 3 | Quadrum could not connect, or could not open the port to share this PC |

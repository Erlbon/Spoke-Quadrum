# Share this PC

Back to the [README](../README.md).

Quadrum can let another computer see and control this PC. You can share while a window is open, or all the time with a
Windows service.

## What the other person can see and do

A person who has the access PIN, and whom you let in, can:

- see your main screen, or any one of your open windows;
- read the titles of all your open windows and the names of their programs;
- use your mouse and keyboard, and type text, unless you let them only look;
- hear the sound of your PC (not in a browser);
- talk to you, and hear you while your microphone is on (not in a browser);
- change the size of your windows, unless you let them only look.

With the mouse and keyboard they can do almost all that you can do: open files, delete them, and send messages in your
name. Quadrum sends no files and does not share your clipboard, but programs on your PC can.

> [!WARNING]
> Give the PIN only to a person that you trust, and stay at your PC. More than one person can connect. To end the access,
> press **Stop sharing**. Quadrum cannot undo what they did. The
> [service](#share-all-the-time-with-a-windows-service) never asks you before someone connects, and always gives control.

## Share while a window is open

1. Open a terminal in the folder of `Quadrum.exe`.
2. Type `.\Quadrum.exe --host-mode`. The window **Spoke-Quadrum Host (LAN / Tailscale)** opens.
3. If Windows Firewall asks, allow private networks only.
4. Tell the other person the address, the access PIN and the TLS SHA-256 fingerprint.
5. When you are ready, press **Stop sharing**.

The other person connects with `Quadrum.exe --protocol quadrum --host <address>`. They compare the fingerprint, then type
the PIN. [Connect to another computer](CONNECT.md#quadrum) tells them how.

Each time you start sharing, Quadrum makes a new PIN of 12 characters. An old PIN then does not work.

After 5 wrong PINs, Quadrum refuses that address for 30 seconds. The time doubles after each 5 more, up to 15 minutes.

### Decide who gets in

When someone has typed the right PIN, Quadrum asks you: **Let them look**, **Let them control** or **Refuse**. If you do not
answer in 30 seconds, it refuses. It asks again when a lost connection comes back.

The question shows the name and the address of the other computer. The other computer chooses its own name, so the name is
no proof of who it is. A browser has no name.

Turn off **Ask me first when someone wants in** when you leave your PC and will connect to it yourself. The PIN is then
enough, and gives control. The tick is on again each time you start sharing.

A Quadrum up to version 0.1.9.2 on the other computer waits only 10 seconds for your answer.

### See who is connected, and end it

**Connected now** in the window shows each person, their address and since when.

- **Look** or **Control** shows what the person can do. Press it to change this at any time.
- **Disconnect** ends the connection of that person. Quadrum then makes a new PIN, which they need to come back. The others
  stay connected, but they also need the new PIN if they lose their connection.

While someone is connected, a small sign at the top of your screen says who sees it. Drag it aside if it is in your way.
**Stop** on the sign ends the sharing for everyone.

Only you can answer the question, turn off the tick, or give more control. Quadrum refuses these clicks and keys from a
person who controls your PC through it. But they could still do it with another program on your PC.

This way of sharing cannot show or control the lock screen, administrator questions (UAC), or programs that run as
administrator. Windows accepts Ctrl+Alt+Del only from the service, so it does not work here. If the other person sends it,
they see a message that says this.

### Talk with the other person

The window has a microphone button. It works when the other person is connected with a Quadrum that has it too.

- Hold the button to talk. Let go to stop.
- Click it briefly to leave the microphone on. Click again to turn it off.

The button is green while your microphone is on. The text beside it tells you if the other person is talking. If more than
one person is connected, they all hear you. When someone new connects, your microphone turns off.

Your microphone is off until you turn it on. Quadrum does not let the other person press this button. But they control your
PC, and could record you with another program on it.

The [service](#share-all-the-time-with-a-windows-service) has no microphone, because no window shows that someone listens.

### Which networks can reach your PC

Quadrum listens on all the networks that your PC is on, not only on the one you use. It uses these ports:

| Port | For |
|---|---|
| 39481 | Quadrum on the other computer |
| 39482 | A browser on the other computer, only when you turn it on |

Change the first port with `--port`. The port for the browser is then one higher.

If another program already uses the first port, Quadrum shows a message with the number of the port, and does not share the
PC. If you change nothing, the service and the window use the same port. If the service runs on this PC, give the window another port, for example
`--host-mode --port 39491`.

> [!WARNING]
> Do not forward these ports in your router, and do not share on a public Wi-Fi. Only the PIN then stands between a stranger
> and your PC. Use Tailscale or another VPN. To undo it, remove the port from the router and press **Stop sharing**.

Quadrum connects directly. It uses no server on the internet.

### What the PIN protects, and what it does not

- Quadrum refuses a person who does not have the PIN.
- Quadrum on the other computer never sends the PIN. It sends a proof that is made from the PIN and the certificate it sees.
  A computer in between has another certificate, so it cannot use that proof to connect to your PC.
- **In a browser, the PIN does not protect against a computer in between.** That computer can change the page, read the PIN
  and control your PC. Only the check of the fingerprint in the browser protects you.
- The PIN does not prove which computer answers. A wrong computer can accept any PIN, show a false screen and read what the
  other person types. Only the check of the fingerprint shows this.
- A computer that gets a proof can try many PINs against it. The PINs that Quadrum makes are too long for this. If you
  choose the PIN of the service yourself, use at least 12 random characters.

## Let someone connect with a browser

The other person then needs no Quadrum.

1. In the host window, tick **Enable LAN browser viewer (HTTPS port 39482)**. The window shows an address.
2. Give the other person that address, the PIN and the fingerprint.
3. They open the address in a browser. The browser warns them that it does not know the certificate.
4. They open the details of the certificate and compare its SHA-256 fingerprint with yours.
5. If the two are the same, they continue, type the PIN and press **Connect**.

> [!WARNING]
> Do not continue in the browser if the fingerprint is different. Another computer can then be between you, and it can take
> over the session. If this occurs, press **Stop sharing** and start again: you then get a new PIN.

The browser shows the screen and, if you allow it, controls the PC. It plays no sound. The option `--web-port <port>` also turns the
browser viewer on, with the port that you choose.

## Share all the time, with a Windows service

The service shares the PC from the moment Windows starts, also when nobody has signed in. It runs with the highest rights
in Windows (SYSTEM).

> [!WARNING]
> Install the service only on a PC that you want to control when nobody is there. A person with the PIN can use the lock
> screen, answer administrator questions and press Ctrl+Alt+Del. No window shows that the PC is shared. To end this, use
> `--uninstall-service`.

### Install the service

> [!WARNING]
> Put Quadrum in a folder with nothing else in it. The installation changes the owner and the permissions of everything in that
> folder. Quadrum does not put the old permissions back.

1. Extract `Spoke-Quadrum-<version>-win-x64.zip` to a folder of its own directly in Program Files, for example
   `C:\Program Files\Spoke-Quadrum`. Do not copy the Quadrum that Roda put on your PC: it uses the .NET in Roda's folder.
2. Open a terminal as administrator in that folder.
3. Type `.\Quadrum.exe --install-service`. The PC is now shared, and again each time Windows starts.
4. Open `C:\ProgramData\Spoke-Quadrum\host-config.json` as administrator. The PIN is after `HostPin`.
5. Open `C:\ProgramData\Spoke-Quadrum\Logs\service.log` as administrator to find the fingerprint.

These commands show nothing in the terminal. If the service does not start, read the log.

The port is 39481. To use another one, add it in step 3, for example `.\Quadrum.exe --install-service --port 40000`. You can
also do this later: the service starts again with the new port and keeps its PIN. The other person must connect to the same port.

If you make a mistake in the file and Quadrum cannot read it, the service makes a new file with a new PIN. It keeps your file as
`host-config.json.bad` and writes this in the log.

The PIN in `host-config.json` is not encrypted, and it stays the same. Only administrators can open the folder. The browser
viewer is not available with the service.

So that Ctrl+Alt+Del works, the service changes one Windows policy (`SoftwareSASGeneration`). It saves the old value first.

### Stop or remove the service

- To stop it until Windows starts again, type `.\Quadrum.exe --stop-service` as administrator. To start it before that,
  type `.\Quadrum.exe --start-service`.
- To remove it, type `.\Quadrum.exe --uninstall-service` as administrator.

> [!WARNING]
> Remove the service only when you do not need its PIN. This deletes the PIN, the certificate and the logs, and you cannot get
> them back. If you install it again, the PIN is new and the other computers warn about a changed certificate.

Quadrum also puts the Windows policy back, unless something else changed it. It does not delete the program files.

## The files on this PC

| Folder | File | What is in it |
|---|---|---|
| `%LOCALAPPDATA%\Spoke-Quadrum` | `quadrum-host.pfx` | The certificate of this PC, with its private key |
| `%LOCALAPPDATA%\Spoke-Quadrum` | `trusted-hosts.json` | The computers that you trusted |
| `C:\ProgramData\Spoke-Quadrum` | `host-config.json`, `quadrum-host.pfx`, `Logs` | The PIN, certificate and logs of the service |

> [!WARNING]
> Do not send `quadrum-host.pfx` to anyone. It has no password, and with it another computer can pretend to be yours. If
> someone got it, stop sharing and delete the file. Quadrum makes a new one, and the other computers then warn once.

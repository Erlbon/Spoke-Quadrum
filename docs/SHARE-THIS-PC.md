# Share this PC

Back to the [README](../README.md).

Quadrum can let another computer see and control this PC. You can share while a window is open, or all the time with a
Windows service.

## What the other person can see and do

A person who signs in with your Windows user, or whom you let in, can:

- see any one of your screens, or any one of your open windows (in a browser: only your main screen, or a window);
- read the titles of all your open windows and the names of their programs;
- use your mouse and keyboard, and type text, unless you let them only look;
- hear the sound of your PC (not in a browser);
- read what you copy, files too, and put text, pictures and files on your clipboard, unless you let them only look (not in a browser);
- talk to you, and hear you while your microphone is on (not in a browser);
- change the size of your windows, unless you let them only look.

With the mouse and keyboard they can do almost all that you can do: open files, delete them, and send messages in your
name.

> [!WARNING]
> Let in only a person that you trust, and stay at your PC. Do not tell others your Windows password. More than one person can connect. To end the access,
> press **Stop sharing**. Quadrum cannot undo what they did. The
> [service](#share-all-the-time-with-a-windows-service) never tells you that someone connects, and always gives control.

## Share while a window is open

1. Open `Quadrum.exe`.
2. Press **Share this PC**. The window **Spoke-Quadrum Host (LAN / Tailscale)** opens. The command `.\Quadrum.exe --host-mode` does
   the same.
3. If Windows Firewall asks, allow private networks only.
4. Note the address, the user name and the TLS SHA-256 fingerprint in the window. Give another person only the address and the
   fingerprint.
5. When you are ready, press **Stop sharing**.

On the other computer, open `Quadrum.exe`, choose **Quadrum** as the kind of connection, connect to the address, and compare the fingerprint.
[Connect to another computer](CONNECT.md#quadrum) tells how. There are two ways in:

| On the other computer | What happens here |
|---|---|
| **Sign in** with the user name and password that you use on this PC, or those of an administrator of it | You are told, and can say no for 5 seconds. Then they get control |
| **Ask to be let in**, with nothing to type | They get in only if you press a button within 30 seconds |

So you can reach your own PC when nobody is at it, and someone who helps you needs no password.

After 5 failed attempts, Quadrum refuses that address for 30 seconds. The time doubles after each 5 more, up to 15 minutes. If
your PC has Windows' own limit for wrong passwords, these attempts count there too.

> [!NOTE]
> Windows does not let a user without a password sign in over the network, and Quadrum follows that. Give the user a password,
> or use **Ask to be let in**.

### Decide who gets in

When someone wants in, a window opens on this PC with **Let them look**, **Let them control** and **Refuse**, and counts down. The
window also opens when a lost connection comes back. If you refuse someone who signed in, their address then gets in only when
you press a button. This ends when you let them in, or stop sharing.

The window shows the name and the address of the other computer, and the user who signed in. The other computer chooses its own
name, so the name is no proof of who it is. A browser has no name.

A Quadrum up to version 0.1.9.2 on the other computer still asks for a PIN. They can type anything there: you are asked to let
them in, and they wait only 10 seconds for your answer. Such a version cannot sign in.

### See who is connected, and end it

**Connected now** in the window shows each person, their address and since when.

- **Look** or **Control** shows what the person can do. Press it to change this at any time.
- **Disconnect** ends the connection of that person. To come back, they need you to press a button, also with the right
  password. The others stay connected.

While someone is connected, a small sign at the top of your screen says who sees it. Drag it aside if it is in your way.
**Stop** on the sign ends the sharing for everyone.

Only you can answer the question or give more control. Quadrum refuses these clicks and keys from a
person who controls your PC through it. But they could still do it with another program on your PC.

This way of sharing cannot show or control the lock screen, administrator questions (UAC), or programs that run as
administrator. Windows accepts Ctrl+Alt+Del only from the service, so it does not work here. If the other person sends it,
they see a message that says this.

### Share the clipboard

What you copy on one PC can be pasted on the other: text, pictures and files. When someone connects, what they copied last replaces
what is on your clipboard. What you copied before that is not sent to them.

To stop it, take the tick off **Share the clipboard with those who control this PC**. Only you can do that, not the person who
controls your PC through Quadrum. If more than one person controls your PC, they all share the one clipboard.

> [!WARNING]
> While someone controls your PC, they can read a password that you copy, and get the files that you copy. Take the tick off first.

The [service](#share-all-the-time-with-a-windows-service) always shares the clipboard with the person who signed in.
It reads only the files that the Windows user at that PC may open.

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
> Do not forward these ports in your router, and do not share on a public Wi-Fi. Only your Windows password then stands
> between a stranger and your PC. Use Tailscale or another VPN. To undo it, remove the port from the router and press **Stop sharing**.

Quadrum connects directly. It uses no server on the internet.

### What the sign-in protects, and what it does not

- Quadrum uses the sign-in of Windows itself. It lets in the user who shares the PC and administrators of the PC, nobody else.
- Quadrum on the other computer never sends the password. It sends a proof that counts only for the certificate it sees. A
  computer in between has another certificate, so it cannot use that proof to connect to your PC.
- The sign-in does not prove which computer answers. A wrong computer can accept any password, show a false screen and read what
  the other person types. Only the check of the fingerprint shows this.
- A computer that gets a proof can try many passwords against it. Use a long password.
- Some companies turn off the way of signing in that Quadrum uses (NTLM). Only **Ask to be let in** then works.

## Let someone connect with a browser

The other person then needs no Quadrum.

1. In the host window, tick **Enable LAN browser viewer (HTTPS port 39482)**. The window shows an address.
2. Give the other person that address and the fingerprint.
3. They open the address in a browser. The browser warns them that it does not know the certificate.
4. They open the details of the certificate and compare its SHA-256 fingerprint with yours.
5. If the two are the same, they continue and press **Connect**. You then have 30 seconds to let them in. A browser cannot sign
   in with a password.

> [!WARNING]
> Do not continue in the browser if the fingerprint is different. Another computer can then be between you, and it can take
> over the session. If this occurs, press **Stop sharing**.

The browser shows the screen and, if you allow it, controls the PC. It plays no sound. The option `--web-port <port>` also turns the
browser viewer on, with the port that you choose.

## Share all the time, with a Windows service

The service shares the PC from the moment Windows starts, also when nobody has signed in. It runs with the highest rights
in Windows (SYSTEM).

> [!WARNING]
> Install the service only on a PC that you want to control when nobody is there. A person who signs in can use the lock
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
4. Open `C:\ProgramData\Spoke-Quadrum\Logs\service.log` as administrator to find the fingerprint.

These commands show nothing in the terminal. If the service does not start, read the log.

The port is 39481. To use another one, add it in step 3, for example `.\Quadrum.exe --install-service --port 40000`. You can
also do this later: the service starts again with the new port. The other person must connect to the same port.

If you make a mistake in the file and Quadrum cannot read it, the service makes a new file with the usual port. It keeps your file as
`host-config.json.bad` and writes this in the log.

To connect, sign in with an administrator of the PC. That works from the first time, with nothing to set up on the PC but the
service. The service asks nobody, so **Ask to be let in** and the browser viewer are not available with it. A service that you
installed with an older version had a PIN. It is no longer used.

So that Ctrl+Alt+Del works, the service changes one Windows policy (`SoftwareSASGeneration`). It saves the old value first.

### Stop or remove the service

- To stop it until Windows starts again, type `.\Quadrum.exe --stop-service` as administrator. To start it before that,
  type `.\Quadrum.exe --start-service`.
- To remove it, type `.\Quadrum.exe --uninstall-service` as administrator.

> [!WARNING]
> This also deletes the certificate and the logs, and you cannot get them back. If you install the service again, the other
> computers warn about a changed certificate.

Quadrum also puts the Windows policy back, unless something else changed it. It does not delete the program files.

## The files on this PC

**Your folder** is `Home\<your user name>\Quadrum` in the Roda folder (usually `C:\Roda`). Without Roda on the PC, it is
`%LOCALAPPDATA%\Spoke-Quadrum`. Quadrum moves the files from there when it finds Roda. The files of the service stay in
`C:\ProgramData`: it runs before anyone signs in, and only administrators can open that folder.

| Folder | File | What is in it |
|---|---|---|
| Your folder | `quadrum-host.pfx` | The certificate of this PC, with its private key |
| Your folder | `trusted-hosts.json` | The computers that you trusted |
| Your folder | `used-computers.json` | The computers in the list **Used before**: name, kind and user name |
| `C:\ProgramData\Spoke-Quadrum` | `host-config.json`, `quadrum-host.pfx`, `Logs` | The port, certificate and logs of the service |

> [!WARNING]
> Do not send `quadrum-host.pfx` to anyone. It has no password, and with it another computer can pretend to be yours. If
> someone got it, stop sharing and delete the file. Quadrum makes a new one, and the other computers then warn once.

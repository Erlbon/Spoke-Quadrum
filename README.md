# Spoke-Quadrum

Spoke-Quadrum opens a window on another computer: you see its screen and use your own mouse and keyboard there. It can
also share your own PC, so that you can control it from another one. It works alone or with
[Roda](https://github.com/Erlbon/Roda).

## Download

1. Open the [latest release](https://github.com/Erlbon/Spoke-Quadrum/releases/latest).
2. Download the file `Spoke-Quadrum-<version>-win-x64.zip`.
3. Extract the zip to a folder of its own. There is no setup program.

The smaller file, `Spoke-Quadrum-<version>-win-x64-net10.zip`, is for Roda, which has .NET 10 for it.

The file `SHA256SUMS` on the same page has the checksums of the zips.

## What it can do

| You want to use | What Quadrum opens |
|---|---|
| A Windows PC with Remote Desktop | An RDP session, also through an RD Gateway |
| A PC with a VNC server, or a QEMU virtual machine | A VNC session |
| A PC that runs Quadrum | Its full desktop, one screen at a time, or one window of it |
| A computer with an SSH server | A terminal |
| Linux in WSL on your own PC | A terminal |

If the connection stops, Quadrum tries again for 2 minutes. Each session is a program of its own, so one that stops does
not close the others.

## What you need

- A PC with 64-bit Windows 10 or 11.
- A network that both computers are on: your home or office network, or a private network such as Tailscale.

> [!WARNING]
> Do not open a port for Quadrum, Remote Desktop or VNC to the internet, for example in your router. Anyone on the
> internet can then try to sign in to your PC. To connect from another place, use Tailscale, another VPN or an RD Gateway.
> If you opened such a port, close it in the router.

## First steps

With Roda, choose a computer in its list of machines. Roda starts Quadrum for you.

Without Roda, open `Quadrum.exe`:

1. Type the name or address of the other computer, and choose the kind of connection.
2. Press **Connect**, and sign in when you are asked.
3. To close the session, press **Disconnect** in the strip at the top.

Next time, the computer is in the list **Used before**. To let someone see this PC, press **Share this PC**. You can also
[start Quadrum with a command](docs/CONNECT.md#start-a-session).

In full screen, the strip goes away. To see it, move the mouse to the top edge or press **Ctrl+Alt+Home**.

## Learn more

- [Connect to another computer](docs/CONNECT.md): all kinds of session, how to trust a computer, passwords, and what the
  other computer gets from yours.
- [Share this PC](docs/SHARE-THIS-PC.md): reach your own PC with your Windows password, or let someone in. Read its warnings first.
- [Quadrum for developers](docs/DEVELOPING.md): the build, the tests and the design.

## Help

Questions, bugs and ideas: [open an issue](https://github.com/Erlbon/Spoke-Quadrum/issues). Do not put passwords, PINs or
addresses in it.

To tell us about a security problem, follow the
[security page](https://github.com/Erlbon/.github/blob/main/SECURITY.md). Do not write about it in public.

## Licence

Apache License 2.0, see [LICENSE](LICENSE). For the parts that others made, see
[THIRD-PARTY-NOTICES.md](THIRD-PARTY-NOTICES.md).

using System.Buffers.Binary;
using System.Collections.Concurrent;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using System.Windows.Input;
using System.Windows.Threading;
using MarcusW.VncClient;
using MarcusW.VncClient.Protocol;
using MarcusW.VncClient.Protocol.Implementation;
using MarcusW.VncClient.Protocol.Implementation.Services.Transports;
using MarcusW.VncClient.Protocol.SecurityTypes;
using MarcusW.VncClient.Security;
using Microsoft.Extensions.Logging.Abstractions;
using Quadrum.Core;
using Quadrum.Vnc;
using Xunit;

namespace Quadrum.Tests;

public sealed class VncTests
{
    [DllImport("user32.dll")] private static extern int GetKeyboardLayoutList(int count, [Out] IntPtr[]? layouts);

    private const byte VkShift = 0x10, VkControl = 0x11, VkMenu = 0x12;

    private static char? Typed(uint vk, IntPtr layout, out bool isAccent, params byte[] held)
    {
        var state = new byte[256];
        foreach (byte key in held) state[key] = 0x80;
        return VncKeyboard.CharacterOf(vk, state, layout, out isAccent);
    }

    [Fact]
    public void Keyboard_UsesTheNorwegianLayout()
    {
        var layouts = new IntPtr[GetKeyboardLayoutList(0, null)];
        GetKeyboardLayoutList(layouts.Length, layouts);
        IntPtr norwegian = layouts.FirstOrDefault(l => (l.ToInt64() & 0xFFFF) == 0x0414);
        if (norwegian == IntPtr.Zero) return; // loading it here would change this PC's keyboard list

        Assert.Equal('ø', Typed(0xC0, norwegian, out _));
        Assert.Equal('Ø', Typed(0xC0, norwegian, out _, VkShift));
        Assert.Equal('@', Typed('2', norwegian, out _, VkControl, VkMenu));
        Assert.Equal('c', Typed('C', norwegian, out _, VkControl));
        Assert.Null(Typed(0xBA, norwegian, out bool isAccent)); // the ¨ key
        Assert.True(isAccent);
    }

    [Fact]
    public void Keyboard_ReleasesWhatItPressedAndMarksExtendedKeys()
    {
        var sent = new List<(KeySymbol Symbol, uint Position, bool Pressed)>();
        var keyboard = new VncKeyboard((symbol, position, pressed) => sent.Add((symbol, position, pressed)), () => true);

        keyboard.Press(Key.Left, 1, isRepeat: false);
        keyboard.Press(Key.A, 2, isRepeat: false);
        keyboard.ReleaseAll();

        Assert.Equal(((KeySymbol)0xFF51, 0xCBu, true), sent[0]);
        Assert.Equal(0x1Eu, sent[1].Position);
        Assert.Equal(sent.Take(2).Select(k => (k.Symbol, k.Position)).Order(), sent.Skip(2).Select(k => (k.Symbol, k.Position)).Order());
        Assert.All(sent.Skip(2), k => Assert.False(k.Pressed));
    }

    [Fact]
    public void Keyboard_SendsAltGrWithoutItsExtraCtrl()
    {
        var sent = new List<(KeySymbol Symbol, bool Pressed)>();
        var keyboard = new VncKeyboard((symbol, _, pressed) => sent.Add((symbol, pressed)), () => true);

        keyboard.Press(Key.LeftCtrl, 5, isRepeat: false);
        keyboard.Press(Key.RightAlt, 5, isRepeat: false);

        Assert.Equal([((KeySymbol)0xFFE3, true), ((KeySymbol)0xFFE3, false), ((KeySymbol)0xFE03, true)], sent);
    }

    [Fact]
    public async Task Driver_AsksAgainAfterAWrongPasswordAndSendsKeyPositions()
    {
        using var server = new SmallVncServer(refusals: 1);
        using var ui = new UiThread();
        var prompts = new ConcurrentQueue<bool>();
        using var target = new VncRenderTarget(ui.Dispatcher);
        using var driver = new VncSessionDriver(
            new SessionLaunchOptions { Host = "127.0.0.1", Port = server.Port }, target, ui.Dispatcher,
            lastOneFailed => { prompts.Enqueue(lastOneFailed); return "made-up"; });
        driver.Start();

        Assert.True(SpinWait.SpinUntil(() => driver.SendsKeyPositions, 10_000), "The server's key position support was not noticed.");
        Assert.Equal([false, true], prompts);

        driver.SendKey((KeySymbol)'ø', 0x27, true);
        byte[] message = await server.KeyMessage.WaitAsync(TimeSpan.FromSeconds(10));
        Assert.Equal([255, 0, 0, 1, 0, 0, 0, 0xF8, 0, 0, 0, 0x27], message);

        var dropped = new TaskCompletionSource();
        driver.Reconnecting += (_, _) => dropped.TrySetResult();
        server.Dispose();
        await dropped.Task.WaitAsync(TimeSpan.FromSeconds(10));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Driver_SharesTheClipboardOnlyWhenItIsTicked(bool ticked)
    {
        using var server = new SmallVncServer(refusals: 0);
        using var ui = new UiThread();
        using var target = new VncRenderTarget(ui.Dispatcher);
        var options = new SessionLaunchOptions { Host = "127.0.0.1", Port = server.Port };
        options.Devices.VncClipboard = ticked;
        using var driver = new VncSessionDriver(options, target, ui.Dispatcher, _ => "made-up");
        var received = new BlockingCollection<string>();
        driver.ClipboardReceived += received.Add;
        var connected = new TaskCompletionSource();
        driver.Connected += _ => connected.TrySetResult();
        driver.Start();
        await connected.Task.WaitAsync(TimeSpan.FromSeconds(10));
        Assert.True(SpinWait.SpinUntil(() => driver.SendsKeyPositions, 10_000), "The server's key position support was not noticed.");

        driver.SendClipboard("blåbær" + Environment.NewLine + "2"); // the server sends it back, and then a text of its own
        if (ticked)
        {
            Assert.Equal([6, 0, 0, 0, 0, 0, 0, 8, (byte)'b', (byte)'l', 0xE5, (byte)'b', 0xE6, (byte)'r', 10, (byte)'2'], await server.CutText.WaitAsync(TimeSpan.FromSeconds(10)));
            Assert.True(received.TryTake(out string? text, 10_000));
            Assert.Equal("ø" + Environment.NewLine, text);
        }
        else
        {
            driver.SendKey((KeySymbol)'x', 1, true); // comes after it
            await server.KeyMessage.WaitAsync(TimeSpan.FromSeconds(10));
            Assert.False(server.CutText.IsCompleted);
        }
    }

    [Fact]
    public async Task Driver_EndsWhenThePasswordPromptIsCancelled()
    {
        using var server = new SmallVncServer(refusals: 0);
        using var ui = new UiThread();
        using var target = new VncRenderTarget(ui.Dispatcher);
        using var driver = new VncSessionDriver(
            new SessionLaunchOptions { Host = "127.0.0.1", Port = server.Port }, target, ui.Dispatcher, _ => null);
        var ended = new TaskCompletionSource<int>();
        driver.Ended += (_, exitCode) => ended.TrySetResult(exitCode);
        driver.Start();

        Assert.Equal(QuadrumExitCodes.ConnectFailed, await ended.Task.WaitAsync(TimeSpan.FromSeconds(10)));
    }

    [Fact]
    public async Task Driver_ClosesWhileTheServerStaysSilent()
    {
        using var server = new SmallVncServer(refusals: 0);
        using var ui = new UiThread();
        using var target = new VncRenderTarget(ui.Dispatcher);
        var driver = new VncSessionDriver(
            new SessionLaunchOptions { Host = "127.0.0.1", Port = server.Port }, target, ui.Dispatcher, _ => "made-up");
        driver.Start();
        Assert.True(SpinWait.SpinUntil(() => driver.SendsKeyPositions, 10_000), "The driver did not connect.");

        await Task.Run(driver.Dispose).WaitAsync(TimeSpan.FromSeconds(3));
        await server.ClientLeft.WaitAsync(TimeSpan.FromSeconds(3));
    }

    /// <summary>With the library's own sender this ends the whole process.</summary>
    [Fact]
    public async Task Connection_StopsItsIdleSenderWithoutEndingTheProcess()
    {
        using var server = new SmallVncServer(refusals: 0);
        RfbConnectionContext? context = null;
        var client = new VncClient(NullLoggerFactory.Instance, new VncImplementation(
            c => DefaultImplementation.GetDefaultMessageTypes(context = c), DefaultImplementation.GetDefaultEncodingTypes));
        var connection = await client.ConnectAsync(new ConnectParameters
        {
            TransportParameters = new TcpTransportParameters { Host = "127.0.0.1", Port = server.Port },
            AuthenticationHandler = new MadeUpPassword(),
        });

        await context!.MessageSender!.StopSendLoopAsync().WaitAsync(TimeSpan.FromSeconds(3));
        await connection.CloseAsync().WaitAsync(TimeSpan.FromSeconds(3));
    }

    private sealed class MadeUpPassword : IAuthenticationHandler
    {
        public Task<TInput> ProvideAuthenticationInputAsync<TInput>(
            RfbConnection connection, ISecurityType securityType, IAuthenticationInputRequest<TInput> request)
            where TInput : class, IAuthenticationInput
            => Task.FromResult((TInput)(object)new PasswordAuthenticationInput("made-up"));
    }

    private sealed class UiThread : IDisposable
    {
        public Dispatcher Dispatcher { get; }

        public UiThread()
        {
            var ready = new TaskCompletionSource<Dispatcher>();
            var thread = new Thread(() => { ready.SetResult(Dispatcher.CurrentDispatcher); Dispatcher.Run(); }) { IsBackground = true };
            thread.SetApartmentState(ApartmentState.STA);
            thread.Start();
            Dispatcher = ready.Task.Result;
        }

        public void Dispose() => Dispatcher.InvokeShutdown();
    }

    /// <summary>Speaks just enough RFB 3.8 on loopback to refuse or accept a password and confirm QEMU's key extension.</summary>
    private sealed class SmallVncServer : IDisposable
    {
        private readonly TcpListener _listener = new(IPAddress.Loopback, 0);
        private readonly TaskCompletionSource<byte[]> _keyMessage = new();
        private readonly TaskCompletionSource<byte[]> _cutText = new();
        private readonly TaskCompletionSource _clientLeft = new();
        private int _refusals;
        private volatile TcpClient? _current;

        public int Port => ((IPEndPoint)_listener.LocalEndpoint).Port;
        public Task<byte[]> KeyMessage => _keyMessage.Task;
        public Task<byte[]> CutText => _cutText.Task;
        public Task ClientLeft => _clientLeft.Task;

        public SmallVncServer(int refusals)
        {
            _refusals = refusals;
            _listener.Start();
            _ = Task.Run(async () =>
            {
                while (true)
                {
                    using var client = await _listener.AcceptTcpClientAsync();
                    _current = client;
                    try { Serve(client.GetStream()); }
                    catch (Exception ex) when (ex is IOException or ObjectDisposedException) { _clientLeft.TrySetResult(); }
                }
            });
        }

        private void Serve(NetworkStream s)
        {
            byte[] Read(int count) { var b = new byte[count]; s.ReadExactly(b); return b; }

            s.Write("RFB 003.008\n"u8);
            Read(12);
            s.Write([1, 2]); // one security type: password
            Read(1);
            s.Write(new byte[16]);
            Read(16);
            if (_refusals-- > 0)
            {
                s.Write([0, 0, 0, 1, 0, 0, 0, 2, (byte)'n', (byte)'o']);
                return;
            }
            s.Write(new byte[4]);
            Read(1);
            s.Write([0, 16, 0, 16, 32, 24, 0, 1, 0, 255, 0, 255, 0, 255, 16, 8, 0, 0, 0, 0, 0, 0, 0, 1, (byte)'t']);

            while (true)
            {
                byte type = Read(1)[0];
                switch (type)
                {
                    case 0: Read(19); break;
                    case 2:
                        int count = BinaryPrimitives.ReadUInt16BigEndian(Read(3).AsSpan(1));
                        bool asked = false;
                        for (int i = 0; i < count; i++) asked |= BinaryPrimitives.ReadInt32BigEndian(Read(4)) == -258;
                        if (asked) s.Write([0, 0, 0, 1, 0, 0, 0, 0, 0, 0, 0, 0, 0xFF, 0xFF, 0xFE, 0xFE]);
                        break;
                    case 3: Read(9); break;
                    case 4: Read(7); break;
                    case 5: Read(5); break;
                    case 6:
                        byte[] head = Read(7);
                        byte[] text = Read(BinaryPrimitives.ReadInt32BigEndian(head.AsSpan(3)));
                        s.Write([3, .. head, .. text]);
                        s.Write([3, 0, 0, 0, 0, 0, 0, 2, 0xF8, 10]);
                        _cutText.TrySetResult([type, .. head, .. text]);
                        break;
                    case 255: _keyMessage.TrySetResult([type, .. Read(11)]); break;
                    default: throw new IOException($"Unexpected message {type}");
                }
            }
        }

        /// <summary>Hangs up as well.</summary>
        public void Dispose()
        {
            _listener.Stop();
            _current?.Close();
        }
    }
}

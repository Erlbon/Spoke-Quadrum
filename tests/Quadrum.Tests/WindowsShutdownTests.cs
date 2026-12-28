using System.Diagnostics;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using System.Text;
using Xunit;

namespace Quadrum.Tests;

/// <summary>Quadrum.exe on a desktop of its own, so that nothing shows on the screen and nothing else is told to close.</summary>
public sealed class WindowsShutdownTests
{
    [Fact]
    public async Task Quadrum_ends_when_Windows_shuts_down_while_the_sign_in_dialog_is_open()
    {
        using var server = new TcpListener(IPAddress.Loopback, 0);
        server.Start();
        string name = "quadrum-test-" + Guid.NewGuid().ToString("N");
        IntPtr desktop = CreateDesktopW(name, 0, 0, 0, 0x01FF, 0);
        Assert.NotEqual(IntPtr.Zero, desktop);
        string exe = Path.Combine(AppContext.BaseDirectory, "Quadrum.exe");
        var start = new StartupInfo { Size = Marshal.SizeOf<StartupInfo>(), Desktop = "WinSta0\\" + name };
        var line = new StringBuilder($"\"{exe}\" --protocol rdp --host 127.0.0.1 --port {((IPEndPoint)server.LocalEndpoint).Port} --title Test");
        Assert.True(CreateProcessW(exe, line, 0, 0, false, 0, 0, AppContext.BaseDirectory, ref start, out var started));
        CloseHandle(started.Process);
        CloseHandle(started.Thread);
        using var quadrum = Process.GetProcessById(started.ProcessId);
        try
        {
            using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(30));
            using var client = await server.AcceptTcpClientAsync(limit.Token);
            var stream = client.GetStream();
            await stream.ReadExactlyAsync(new byte[11], limit.Token);
            // "Network Level Authentication, please": the control asks for a user name and a password
            await stream.WriteAsync(new byte[] { 3, 0, 0, 19, 14, 0xD0, 0, 0, 0x12, 0x34, 0, 2, 0, 8, 0, 2, 0, 0, 0 }, limit.Token);
            while (!Windows(desktop).Any(w => w.Class.StartsWith("Credential Dialog")))
                await Task.Delay(200, limit.Token);

            foreach (var window in Windows(desktop).Where(w => w.ProcessId == quadrum.Id))
                SendMessageTimeoutW(window.Handle, WmQueryEndSession, 0, 0, 0, 5000, out _);

            Assert.True(quadrum.WaitForExit(5000), "Quadrum was still running 5 seconds after Windows asked it to close.");
        }
        finally
        {
            if (!quadrum.HasExited) quadrum.Kill();
            CloseDesktop(desktop);
        }
    }

    private static List<(IntPtr Handle, int ProcessId, string Class)> Windows(IntPtr desktop)
    {
        var found = new List<(IntPtr, int, string)>();
        EnumDesktopWindows(desktop, (window, _) =>
        {
            var name = new StringBuilder(256);
            GetClassNameW(window, name, name.Capacity);
            GetWindowThreadProcessId(window, out int process);
            found.Add((window, process, name.ToString()));
            return true;
        }, 0);
        return found;
    }

    private const uint WmQueryEndSession = 0x11;

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct StartupInfo
    {
        public int Size;
        public string? Reserved, Desktop, Title;
        public int X, Y, Width, Height, Columns, Rows, Fill, Flags;
        public short Show, ReservedBytes;
        public IntPtr ReservedData, Input, Output, Error;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct ProcessInformation
    {
        public IntPtr Process, Thread;
        public int ProcessId, ThreadId;
    }

    private delegate bool WindowFound(IntPtr window, IntPtr data);

    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern IntPtr CreateDesktopW(string name, IntPtr device, IntPtr mode, int flags, uint access, IntPtr security);

    [DllImport("user32.dll")]
    private static extern bool CloseDesktop(IntPtr desktop);

    [DllImport("user32.dll")]
    private static extern bool EnumDesktopWindows(IntPtr desktop, WindowFound found, IntPtr data);

    [DllImport("user32.dll")]
    private static extern int GetWindowThreadProcessId(IntPtr window, out int process);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern int GetClassNameW(IntPtr window, StringBuilder name, int length);

    [DllImport("user32.dll")]
    private static extern IntPtr SendMessageTimeoutW(IntPtr window, uint message, IntPtr w, IntPtr l, uint flags, uint timeout, out IntPtr result);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool CreateProcessW(string program, StringBuilder line, IntPtr process, IntPtr thread, bool inherit, uint flags, IntPtr environment, string folder, ref StartupInfo start, out ProcessInformation started);

    [DllImport("kernel32.dll")]
    private static extern bool CloseHandle(IntPtr handle);
}

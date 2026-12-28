// WH_KEYBOARD_LL foreground-gated hook pattern adapted from ErnieBernie10/RDPilot (MIT License;
// see THIRD-PARTY-NOTICES.md), tailored for Roda card 2564A (fullscreen-only Windows-key capture
// and Ctrl+Alt+Home escape back to Roda).
using System.Runtime.InteropServices;
using Quadrum.Core;

namespace Quadrum.Win32;

public readonly record struct InterceptedKeyEventArgs(uint VirtualKeyCode, bool IsUp);

/// <summary>
/// Installs a Win32 <c>WH_KEYBOARD_LL</c> hook ONLY while the viewer is in full screen with its
/// chrome tucked, or an RDP session's window is active (never while idle). Forwards Windows shell shortcuts to the remote
/// session for VNC / Quadrum Peer and catches <c>Ctrl+Alt+Home</c> across all protocols (including
/// native RDP child HWNDs) to hand keys and bars back to Roda (card 2564A).
/// </summary>
public sealed class FullscreenKeyboardHook : IDisposable
{
    private const int WhKeyboardLowLevel = 13;
    private const int HcAction = 0;
    private const uint LowLevelKeyUp = 0x80;
    private const uint GaRoot = 2;
    private static readonly IntPtr SuppressKey = new(1);

    private readonly LowLevelKeyboardProc _callback;
    private readonly FullscreenKeyInterceptLogic _logic = new();
    private IntPtr _hookHandle;
    private IntPtr _windowHandle;
    private bool _engaged;
    private bool _captureSystemKeys;
    private bool _disposed;

    public event Action? ReleaseToRodaRequested;
    public event Action<InterceptedKeyEventArgs>? KeyIntercepted;

    public FullscreenKeyboardHook()
    {
        _callback = OnKeyboardEvent;
    }

    public void Attach(IntPtr windowHandle)
    {
        _windowHandle = windowHandle;
    }

    /// <summary>
    /// Engages or disengages the hook. Uninstalling when disengaged guarantees zero idle hook overhead.
    /// Returns any previously forwarded keys that must receive synthetic key-up events remotely.
    /// </summary>
    public uint[] SetEngaged(bool engaged, bool captureSystemKeys)
    {
        if (_disposed) return [];

        _engaged = engaged;
        _captureSystemKeys = captureSystemKeys;

        if (!engaged)
        {
            UninstallHook();
            return _logic.ResetAndDrainForwardedKeys();
        }

        InstallHook();
        return [];
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _engaged = false;
        UninstallHook();
        _logic.ResetAndDrainForwardedKeys();
    }

    private void InstallHook()
    {
        if (_hookHandle != IntPtr.Zero || _windowHandle == IntPtr.Zero) return;
        IntPtr module = GetModuleHandle(null);
        _hookHandle = SetWindowsHookEx(WhKeyboardLowLevel, _callback, module, 0);
    }

    private void UninstallHook()
    {
        if (_hookHandle == IntPtr.Zero) return;
        UnhookWindowsHookEx(_hookHandle);
        _hookHandle = IntPtr.Zero;
    }

    private bool IsViewerWindowForeground()
    {
        if (_windowHandle == IntPtr.Zero) return false;
        IntPtr fg = GetForegroundWindow();
        if (fg == IntPtr.Zero) return false;
        if (fg == _windowHandle) return true;
        return GetAncestor(fg, GaRoot) == _windowHandle;
    }

    private IntPtr OnKeyboardEvent(int nCode, IntPtr wParam, IntPtr lParam)
    {
        try
        {
            if (nCode != HcAction || !_engaged || !IsViewerWindowForeground())
                return CallNextHookEx(IntPtr.Zero, nCode, wParam, lParam);

            // KBDLLHOOKSTRUCT: vkCode (0), scanCode (4), flags (8)
            uint vkCode = (uint)Marshal.ReadInt32(lParam, 0);
            uint hookFlags = (uint)Marshal.ReadInt32(lParam, 8);
            bool isUp = (hookFlags & LowLevelKeyUp) != 0;

            var action = _logic.ProcessKey(vkCode, isUp, _captureSystemKeys);
            if (action == FullscreenHookAction.ReleaseToRoda)
            {
                ReleaseToRodaRequested?.Invoke();
                return SuppressKey;
            }

            if (action == FullscreenHookAction.ForwardToRemote)
            {
                KeyIntercepted?.Invoke(new InterceptedKeyEventArgs(vkCode, isUp));
                return SuppressKey;
            }

            return CallNextHookEx(IntPtr.Zero, nCode, wParam, lParam);
        }
        catch
        {
            return CallNextHookEx(IntPtr.Zero, nCode, wParam, lParam);
        }
    }

    private delegate IntPtr LowLevelKeyboardProc(int nCode, IntPtr wParam, IntPtr lParam);

    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern IntPtr SetWindowsHookEx(int idHook, LowLevelKeyboardProc lpfn, IntPtr hMod, uint dwThreadId);

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool UnhookWindowsHookEx(IntPtr hhk);

    [DllImport("user32.dll")]
    private static extern IntPtr CallNextHookEx(IntPtr hhk, int nCode, IntPtr wParam, IntPtr lParam);

    [DllImport("user32.dll")]
    private static extern IntPtr GetForegroundWindow();

    [DllImport("user32.dll")]
    private static extern IntPtr GetAncestor(IntPtr hwnd, uint gaFlags);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern IntPtr GetModuleHandle(string? lpModuleName);
}

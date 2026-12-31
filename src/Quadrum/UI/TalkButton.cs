using System.ComponentModel;
using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using Quadrum.Core;
using Quadrum.Host;
using Roda.Common;

namespace Quadrum.UI;

/// <summary>The microphone button: talks while held, and stays on after a short click.</summary>
public sealed class TalkButton : Button
{
    private static readonly DependencyPropertyKey IsTalkingKey = DependencyProperty.RegisterReadOnly(
        nameof(IsTalking), typeof(bool), typeof(TalkButton), new PropertyMetadata(false));
    public static readonly DependencyProperty IsTalkingProperty = IsTalkingKey.DependencyProperty;

    private readonly TalkSwitch _switch = new();

    public bool IsTalking => (bool)GetValue(IsTalkingProperty);
    public event Action<bool>? TalkingChanged;

    /// <summary>The person who controls this PC through Quadrum pressed it. Only the person at the PC may turn it on.</summary>
    public event Action? RefusedRemotePress;

    public void HoldKey(bool held)
    {
        if (held && Refuse()) return;
        Change(() => _switch.HoldKey(held));
    }

    public void TurnOff() => Change(_switch.TurnOff);

    public void TurnOn()
    {
        if (!IsTalking) Change(_switch.Toggle);
    }

    protected override void OnPreviewMouseLeftButtonDown(MouseButtonEventArgs e)
    {
        e.Handled = true; // the mouse is followed here; OnClick is for the keyboard and screen readers
        if (Refuse()) return;
        CaptureMouse();
        Change(() => _switch.PressButton(Environment.TickCount64));
    }

    protected override void OnPreviewMouseLeftButtonUp(MouseButtonEventArgs e)
    {
        e.Handled = true;
        Change(() => _switch.ReleaseButton(Environment.TickCount64));
        ReleaseMouseCapture();
    }

    protected override void OnLostMouseCapture(MouseEventArgs e)
    {
        base.OnLostMouseCapture(e);
        Change(_switch.CancelButton);
    }

    protected override void OnClick()
    {
        base.OnClick();
        if (!Refuse()) Change(_switch.Toggle);
    }

    private bool Refuse()
    {
        if (_switch.IsOn || !HostInputInjector.CurrentInputIsRemote) return false;
        RefusedRemotePress?.Invoke();
        return true;
    }

    private void Change(Action change)
    {
        change();
        if (_switch.IsOn == IsTalking) return;
        SetValue(IsTalkingKey, _switch.IsOn);
        // The pointer rests on it after a click: without this the button's lit and pressed looks would hide that the microphone is on.
        if (_switch.IsOn)
        {
            Resources["MenuHeaderButtonRaised"] = Resources["MenuHeaderButtonSunken"] = TryFindResource("QuadrumTalkBg");
            Resources["RodaAccent"] = TryFindResource("QuadrumTalkEdge");
        }
        else Resources.Clear();
        TalkingChanged?.Invoke(_switch.IsOn);
    }

    /// <summary>Quadrum could not open a microphone: says so, with the way to Windows' setting for it.</summary>
    public static void ShowMicrophoneFailed(Window owner)
    {
        if (RodaQuestion.Ask(owner, "Quadrum cannot use a microphone on this PC. None is connected, or Windows does not let programs use it.",
                "Quadrum", "Open microphone settings", cancel: "Close", sign: RodaQuestion.Warning) != true) return;
        try { Process.Start(new ProcessStartInfo("ms-settings:privacy-microphone") { UseShellExecute = true }); }
        catch (Win32Exception) { } // a Windows without its Settings app
    }
}

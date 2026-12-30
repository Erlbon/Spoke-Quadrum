using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;

namespace Quadrum.UI;

/// <summary>The title bar in the frame of every Quadrum window but the remote session. Moves the window.</summary>
public sealed class DialogTitle : Border
{
    protected override void OnMouseLeftButtonDown(MouseButtonEventArgs e)
    {
        base.OnMouseLeftButtonDown(e);
        Window.GetWindow(this)!.DragMove();
    }
}

/// <summary>Minimise or Close in that title bar.</summary>
public sealed class DialogTitleButton : Button
{
    public bool Minimises { get; set; }

    protected override void OnClick()
    {
        base.OnClick();
        var window = Window.GetWindow(this)!;
        if (Minimises) window.WindowState = WindowState.Minimized;
        else window.Close();
    }
}

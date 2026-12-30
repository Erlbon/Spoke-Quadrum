using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Interop;
using Quadrum.Host;
using Roda.Common;

namespace Quadrum.UI;

/// <summary>The small sign at the top of the screen while someone is connected (card 4448B). It can be dragged aside, but not closed.</summary>
public sealed class SharingSign : Window
{
    private const int GWL_EXSTYLE = -20;
    private const int WS_EX_TOOLWINDOW = 0x00000080; // not in Alt+Tab or a window bar
    private const int WS_EX_NOACTIVATE = 0x08000000; // a click does not take the keyboard from another program

    [DllImport("user32.dll")] private static extern int GetWindowLong(IntPtr hwnd, int index);
    [DllImport("user32.dll")] private static extern int SetWindowLong(IntPtr hwnd, int index, int value);

    private readonly TextBlock _who = new() { VerticalAlignment = VerticalAlignment.Center };
    private bool _dragged;
    private bool _sharingEnded;

    public SharingSign(Action stopSharing)
    {
        Title = "Quadrum shares this screen";
        ResizeMode = ResizeMode.NoResize;
        SizeToContent = SizeToContent.WidthAndHeight;
        Topmost = true;
        ShowInTaskbar = false;
        ShowActivated = false;
        Cursor = Cursors.SizeAll;
        SetResourceReference(StyleProperty, "RodaSign");
        Background = System.Windows.Media.Brushes.Transparent; // outside the cut corners
        AutomationProperties.SetLiveSetting(_who, AutomationLiveSetting.Polite);

        var dot = new System.Windows.Shapes.Ellipse { Width = 8, Height = 8, Margin = new Thickness(0, 0, 8, 0), VerticalAlignment = VerticalAlignment.Center };
        dot.SetResourceReference(System.Windows.Shapes.Shape.FillProperty, "QuadrumOkDot");
        var stop = new Hyperlink(new Run("Stop")) { ToolTip = "Stop sharing" };
        AutomationProperties.SetName(stop, "Stop sharing");
        stop.Click += (_, _) => stopSharing();

        var frame = new DecoBorder
        {
            CornerRadius = new CornerRadius(6),
            BorderThickness = new Thickness(1),
            Padding = new Thickness(12, 5, 12, 5),
            Child = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                Children =
                {
                    dot,
                    _who,
                    new TextBlock { Text = "·", Margin = new Thickness(7, 0, 7, 0), VerticalAlignment = VerticalAlignment.Center },
                    new TextBlock(stop) { VerticalAlignment = VerticalAlignment.Center },
                },
            },
        };
        frame.SetResourceReference(Border.BackgroundProperty, "QuadrumBarBg");
        frame.SetResourceReference(Border.BorderBrushProperty, "QuadrumBarEdge");
        Content = frame;

        MouseLeftButtonDown += (_, _) =>
        {
            DragMove();
            _dragged = true;
        };
        SizeChanged += (_, _) =>
        {
            if (_dragged) return;
            Left = SystemParameters.WorkArea.Left + (SystemParameters.WorkArea.Width - ActualWidth) / 2;
            Top = SystemParameters.WorkArea.Top;
        };
    }

    public void ShowFor(HostVisitor[] visitors)
    {
        if (visitors.Length == 0)
        {
            Hide();
            return;
        }
        _who.Text = visitors.Length == 1 ? $"{visitors[0].Name} sees this screen" : $"{visitors.Length} people see this screen";
        Show();
    }

    public void EndSharing()
    {
        _sharingEnded = true;
        Close();
    }

    protected override void OnSourceInitialized(EventArgs e)
    {
        base.OnSourceInitialized(e);
        IntPtr hwnd = new WindowInteropHelper(this).Handle;
        _ = SetWindowLong(hwnd, GWL_EXSTYLE, GetWindowLong(hwnd, GWL_EXSTYLE) | WS_EX_TOOLWINDOW | WS_EX_NOACTIVATE);
    }

    protected override void OnClosing(CancelEventArgs e)
    {
        base.OnClosing(e);
        e.Cancel = !_sharingEnded;
    }
}

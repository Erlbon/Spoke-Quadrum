using System.Windows;
using Quadrum.Host;

namespace Quadrum.UI;

internal static class LocalPerson
{
    /// <summary>Only the person at this PC can press it, not someone who controls the PC through Quadrum.</summary>
    public static void Only(UIElement element)
    {
        element.PreviewMouseDown += RefuseRemote;
        element.PreviewKeyDown += RefuseRemote;
    }

    private static void RefuseRemote(object sender, RoutedEventArgs e) => e.Handled = HostInputInjector.CurrentInputIsRemote;
}

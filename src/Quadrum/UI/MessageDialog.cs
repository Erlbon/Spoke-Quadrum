using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;

namespace Quadrum.UI;

/// <summary>A message in Roda's look, with the action's name on its button.</summary>
public sealed class MessageDialog : Window
{
    private MessageDialog(string text, string action, string? cancel)
    {
        Title = "Spoke-Quadrum";
        SizeToContent = SizeToContent.WidthAndHeight;
        ResizeMode = ResizeMode.NoResize;
        SetResourceReference(StyleProperty, "RodaDialog");

        var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right };
        var act = new Button { Content = action, IsDefault = true, IsCancel = cancel == null, MinWidth = 86 };
        act.Click += (_, _) => DialogResult = true;
        buttons.Children.Add(act);
        if (cancel != null)
            buttons.Children.Add(new Button { Content = cancel, IsCancel = true, MinWidth = 86, Margin = new Thickness(8, 0, 0, 0) });

        var message = new TextBlock { Text = text, TextWrapping = TextWrapping.Wrap, MaxWidth = 400, Margin = new Thickness(0, 0, 0, 16) };
        AutomationProperties.SetHelpText(this, text); // read out when the window opens
        Content = new StackPanel { Margin = new Thickness(18), Children = { message, buttons } };
    }

    /// <summary>True when the person pressed the action.</summary>
    public static bool Show(Window? owner, string text, string action = "OK", string? cancel = null) => new MessageDialog(text, action, cancel)
    {
        Owner = owner,
        WindowStartupLocation = owner == null ? WindowStartupLocation.CenterScreen : WindowStartupLocation.CenterOwner,
    }.ShowDialog() == true;
}

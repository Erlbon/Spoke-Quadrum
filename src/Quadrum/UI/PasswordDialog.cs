using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;

namespace Quadrum.UI;

/// <summary>Minimal Roda-styled password prompt for VNC servers that require a password. Never saved to disk (1810C).</summary>
public sealed class PasswordDialog : Window
{
    private readonly PasswordBox _box = new() { MinWidth = 260, Margin = new Thickness(0, 8, 0, 12), Padding = new Thickness(6, 4, 6, 4) };

    public string? EnteredPassword { get; private set; }

    public PasswordDialog(string machineName, string? promptText = null)
    {
        Title = $"Sign in to {machineName}";
        SizeToContent = SizeToContent.WidthAndHeight;
        ResizeMode = ResizeMode.NoResize;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        SetResourceReference(BackgroundProperty, "QuadrumSurface");
        SetResourceReference(ForegroundProperty, "QuadrumText");

        var ok = new Button { Content = "Connect", IsDefault = true, MinWidth = 84, Margin = new Thickness(0, 0, 8, 0), Padding = new Thickness(10, 5, 10, 5) };
        AutomationProperties.SetName(ok, "Connect");
        ok.Click += (_, _) =>
        {
            EnteredPassword = _box.Password;
            DialogResult = true;
        };

        var cancel = new Button { Content = "Cancel", IsCancel = true, MinWidth = 84, Padding = new Thickness(10, 5, 10, 5) };
        AutomationProperties.SetName(cancel, "Cancel");

        var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right };
        buttons.Children.Add(ok);
        buttons.Children.Add(cancel);

        string resolvedPrompt = string.IsNullOrWhiteSpace(promptText)
            ? $"Password for {machineName} (never saved):"
            : promptText;
        var label = new TextBlock { Text = resolvedPrompt, TextWrapping = TextWrapping.Wrap, MaxWidth = 320 };
        AutomationProperties.SetName(_box, resolvedPrompt);

        var root = new StackPanel { Margin = new Thickness(16) };
        root.Children.Add(label);
        root.Children.Add(_box);
        root.Children.Add(buttons);
        Content = root;

        Loaded += (_, _) => _box.Focus();
    }
}

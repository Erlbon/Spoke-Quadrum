using System.Net;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using Quadrum.Peer;

namespace Quadrum.UI;

/// <summary>Asks for a Windows user of the other PC, or whether to ask the person there instead. The password is never saved (1810C).</summary>
public sealed class SignInDialog : Window
{
    private readonly TextBox _user = new() { MinWidth = 300 };
    private readonly PasswordBox _password = new();

    public SignInChoice? Choice { get; private set; }

    /// <param name="canAsk">Someone at the other PC can be asked. Not so when its Windows service shares it.</param>
    public SignInDialog(string machineName, string? user, bool canAsk)
    {
        Title = $"Sign in to {machineName}";
        SizeToContent = SizeToContent.WidthAndHeight;
        ResizeMode = ResizeMode.NoResize;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        SetResourceReference(StyleProperty, "RodaDialog");

        var connect = new Button { Content = "Connect", IsDefault = true, IsEnabled = false, MinWidth = 86 };
        connect.Click += (_, _) => Choose(new SignInChoice(AccountOf(_user.Text.Trim(), _password.Password)));
        var ask = new Button { Content = "Ask to be let in", ToolTip = "Without a password: someone at the other computer has to let you in", Margin = new Thickness(0, 0, 8, 0) };
        ask.Click += (_, _) => Choose(new SignInChoice(Account: null));
        var cancel = new Button { Content = "Cancel", IsCancel = true, MinWidth = 86, Margin = new Thickness(8, 0, 0, 0) };

        void Check() => connect.IsEnabled = _user.Text.Trim().Length > 0 && _password.Password.Length > 0;
        _user.TextChanged += (_, _) => Check();
        _password.PasswordChanged += (_, _) => Check();
        _user.Text = user ?? "";

        var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 14, 0, 0) };
        if (canAsk) buttons.Children.Add(ask);
        buttons.Children.Add(connect);
        buttons.Children.Add(cancel);

        var root = new StackPanel
        {
            Margin = new Thickness(18),
            Children = { new TextBlock { Text = $"Use a Windows user of {machineName}, as when you sit at it.", TextWrapping = TextWrapping.Wrap, MaxWidth = 340 } },
        };
        AddField(root, "User name", _user);
        AddField(root, "Password (never saved)", _password);
        root.Children.Add(buttons);
        Content = root;

        Loaded += (_, _) => (_user.Text.Length > 0 ? (Control)_password : _user).Focus();
    }

    private static void AddField(Panel parent, string label, Control box)
    {
        AutomationProperties.SetName(box, label);
        parent.Children.Add(new TextBlock { Text = label, FontSize = 12, FontWeight = FontWeights.SemiBold, Margin = new Thickness(0, 10, 0, 2) });
        parent.Children.Add(box);
    }

    private void Choose(SignInChoice choice)
    {
        Choice = choice;
        DialogResult = true;
    }

    /// <summary>"DOMAIN\user", ".\user" (a user of the other PC), "user@domain" or only a name.</summary>
    internal static NetworkCredential AccountOf(string user, string password)
    {
        int slash = user.IndexOf('\\');
        if (slash < 0) return new NetworkCredential(user, password);
        string domain = user[..slash];
        return new NetworkCredential(user[(slash + 1)..], password, domain == "." ? "" : domain);
    }
}

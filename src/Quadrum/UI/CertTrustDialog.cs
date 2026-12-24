using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;
using Quadrum.Core.Protocol;

namespace Quadrum.UI;

/// <summary>
/// Certificate trust prompt implementing card 2566A:
/// - First connection: shows subject, issuer, and SHA-256 fingerprint with "Trust this computer" / "Cancel".
/// - Changed certificate: displays a red warning screen showing previous vs. new fingerprint;
///   only explicitly clicking "Trust the new one" continues.
/// </summary>
public sealed class CertTrustDialog : Window
{
    public bool Approved { get; private set; }

    public CertTrustDialog(string machineName, CertTrustCheck check)
    {
        bool changed = check.Status == CertTrustStatus.Changed;

        Title = changed
            ? $"Certificate changed — {machineName}"
            : $"Verify {machineName}";
        SizeToContent = SizeToContent.WidthAndHeight;
        ResizeMode = ResizeMode.NoResize;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        MaxWidth = 540;
        SetResourceReference(BackgroundProperty, "QuadrumSurface");
        SetResourceReference(ForegroundProperty, "QuadrumText");

        var root = new StackPanel { Margin = new Thickness(18) };

        if (changed)
        {
            var warnBanner = new Border
            {
                Background = new SolidColorBrush(Color.FromRgb(166, 40, 40)),
                Padding = new Thickness(12, 10, 12, 10),
                Margin = new Thickness(0, 0, 0, 12),
                Child = new StackPanel
                {
                    Children =
                    {
                        new TextBlock
                        {
                            Text = "This computer's certificate changed",
                            Foreground = Brushes.White,
                            FontWeight = FontWeights.SemiBold,
                            FontSize = 14,
                        },
                        new TextBlock
                        {
                            Text = $"The identity presented by {machineName} does not match the one you previously trusted. " +
                                   "This can happen after reinstalling Windows or Quadrum, or if someone is intercepting the connection.",
                            Foreground = Brushes.White,
                            TextWrapping = TextWrapping.Wrap,
                            FontSize = 12,
                            Margin = new Thickness(0, 4, 0, 0),
                        },
                    },
                },
            };
            root.Children.Add(warnBanner);
        }
        else
        {
            root.Children.Add(new TextBlock
            {
                Text = $"First time connecting to {machineName}",
                FontWeight = FontWeights.SemiBold,
                FontSize = 14,
                Margin = new Thickness(0, 0, 0, 6),
            });
            root.Children.Add(new TextBlock
            {
                Text = "Compare this fingerprint with the one that the other computer shows. Trust it only if they are the same. Quadrum warns you if it changes later.",
                TextWrapping = TextWrapping.Wrap,
                FontSize = 12,
                Margin = new Thickness(0, 0, 0, 10),
            });
        }

        void AddField(string label, string value, bool mono = false)
        {
            root.Children.Add(new TextBlock
            {
                Text = label,
                FontSize = 11,
                FontWeight = FontWeights.SemiBold,
                Margin = new Thickness(0, 4, 0, 2),
            });
            var tb = new TextBox
            {
                Text = value,
                IsReadOnly = true,
                TextWrapping = TextWrapping.Wrap,
                FontFamily = mono ? new FontFamily("Consolas, Courier New") : FontFamily,
                FontSize = mono ? 11.5 : 12,
                Padding = new Thickness(6, 4, 6, 4),
                Margin = new Thickness(0, 0, 0, 6),
            };
            AutomationProperties.SetName(tb, label);
            root.Children.Add(tb);
        }

        if (changed && !string.IsNullOrWhiteSpace(check.PreviousFingerprint))
            AddField("Previously trusted SHA-256 fingerprint", check.PreviousFingerprint, mono: true);

        AddField(changed ? "New SHA-256 fingerprint" : "SHA-256 fingerprint", check.PresentedFingerprint, mono: true);
        if (!string.IsNullOrWhiteSpace(check.Subject))
            AddField("Subject", check.Subject);
        if (!string.IsNullOrWhiteSpace(check.Issuer))
            AddField("Issuer", check.Issuer);

        var buttons = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            HorizontalAlignment = HorizontalAlignment.Right,
            Margin = new Thickness(0, 10, 0, 0),
        };

        var trustBtn = new Button
        {
            Content = changed ? "Trust the new one" : "Trust this computer",
            IsDefault = !changed,
            MinWidth = 130,
            Margin = new Thickness(0, 0, 8, 0),
            Padding = new Thickness(12, 5, 12, 5),
        };
        if (changed)
            trustBtn.Foreground = new SolidColorBrush(Color.FromRgb(166, 40, 40));
        AutomationProperties.SetName(trustBtn, (string)trustBtn.Content);
        trustBtn.Click += (_, _) =>
        {
            Approved = true;
            DialogResult = true;
        };

        var cancelBtn = new Button
        {
            Content = "Cancel",
            IsCancel = true,
            IsDefault = changed,
            MinWidth = 86,
            Padding = new Thickness(12, 5, 12, 5),
        };
        AutomationProperties.SetName(cancelBtn, "Cancel");

        buttons.Children.Add(trustBtn);
        buttons.Children.Add(cancelBtn);
        root.Children.Add(buttons);

        Content = root;
    }
}

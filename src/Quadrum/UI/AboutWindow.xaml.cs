using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.Reflection;
using System.Windows;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Navigation;
using Quadrum.Win32;

namespace Quadrum.UI;

/// <summary>What Quadrum is and how it differs from other programs. Also what opens when Quadrum starts without a session.</summary>
internal sealed partial class AboutWindow : Window
{
    /// <param name="owner">Null when Quadrum was started without a session.</param>
    public AboutWindow(Window? owner)
    {
        InitializeComponent();
        WindowIcon.Follow(this);
        Owner = owner;
        ShowInTaskbar = owner == null;
        WindowStartupLocation = owner == null ? WindowStartupLocation.CenterScreen : WindowStartupLocation.CenterOwner;
        if (owner == null) FirstSteps.Visibility = Visibility.Visible;

        bool dark = ((System.Windows.Media.SolidColorBrush)FindResource("QuadrumSurface")).Color.G < 128;
        Icon48.Source = WindowIcon.Picture(onLight: !dark, 48);
        Mark.Fill = dark ? System.Windows.Media.Brushes.White : System.Windows.Media.Brushes.Black;
        Version.Text = $"Version {ProgramVersion}, built {BuildDate}";

        AddHandler(Hyperlink.RequestNavigateEvent, new RequestNavigateEventHandler((_, e) => Open(e.Uri.AbsoluteUri)));
        KeyDown += (_, e) => { if (e.Key == Key.Escape) Close(); };
    }

    private static string ProgramVersion => typeof(AboutWindow).Assembly.GetName().Version is { } v ? v.ToString(v.Revision > 0 ? 4 : 3) : "";

    private static string BuildDate => DateTime.ParseExact(
        typeof(AboutWindow).Assembly.GetCustomAttributes<AssemblyMetadataAttribute>().First(a => a.Key == "BuildDate").Value!,
        "yyyy-MM-dd", CultureInfo.InvariantCulture).ToString("d MMM yyyy", CultureInfo.InvariantCulture);

    /// <summary>The page is public, so only versions are filled in: no names or addresses of computers.</summary>
    internal static string FeedbackPage => "https://github.com/Erlbon/Spoke-Quadrum/issues/new?body=" + Uri.EscapeDataString(
        "**What happened, or what would you like?**\n\n\n\n---\nAbout this PC (take out anything you do not want to share; this page is public):\n\n"
        + $"- Quadrum: {ProgramVersion}, built {BuildDate}\n- Windows: {Environment.OSVersion.Version}\n");

    private void OnFeedback(object sender, RoutedEventArgs e) => Open(FeedbackPage);

    private void OnErlbon(object sender, RoutedEventArgs e) => Open("https://erlbon.github.io/");

    private void Open(string page)
    {
        try { Process.Start(new ProcessStartInfo(page) { UseShellExecute = true }); }
        catch (Win32Exception x)
        {
            Note.Text = "Windows could not open the page. " + x.Message;
            Note.Visibility = Visibility.Visible;
        }
    }
}

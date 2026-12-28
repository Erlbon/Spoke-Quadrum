using System.Net.Sockets;
using System.Windows;
using Quadrum.Core;
using Quadrum.Host;
using Quadrum.UI;

namespace Quadrum;

public partial class App : Application
{
    private readonly SessionLaunchOptions _options;
    public int ExitCode { get; private set; } = QuadrumExitCodes.NormalClose;

    public App(SessionLaunchOptions options)
    {
        _options = options;
    }

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);

        string themeUri = _options.ParsedTheme == ViewerTheme.Dark
            ? "Themes/Dark.xaml"
            : "Themes/MetalLight.xaml";
        Resources.MergedDictionaries.Add(new ResourceDictionary
        {
            Source = new Uri(themeUri, UriKind.Relative),
        });

        Window win;
        try
        {
            win = _options.RunMode == QuadrumRunMode.Host
                ? new HostStatusWindow(_options)
                : new ViewerWindow(_options);
        }
        catch (SocketException ex) when (_options.RunMode == QuadrumRunMode.Host)
        {
            MessageBox.Show(QuadrumHostServer.PortErrorText(_options.Port, ex), "Spoke-Quadrum", MessageBoxButton.OK, MessageBoxImage.Warning);
            ExitCode = QuadrumExitCodes.ConnectFailed;
            Shutdown();
            return;
        }
        MainWindow = win;
        win.Closed += (_, _) =>
        {
            if (win is ViewerWindow vw) ExitCode = vw.ExitCode;
        };
        win.Show();
    }

    // Windows shuts down or signs out. Closing the window here would wait for the Remote Desktop control's sign-in dialog, which nobody answers.
    protected override void OnSessionEnding(SessionEndingCancelEventArgs e) => Environment.Exit(QuadrumExitCodes.NormalClose);
}

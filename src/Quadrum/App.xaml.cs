using System.Windows;
using Quadrum.Core;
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

        Window win = _options.RunMode == QuadrumRunMode.Host
            ? new HostStatusWindow(_options)
            : new ViewerWindow(_options);
        MainWindow = win;
        win.Closed += (_, _) =>
        {
            if (win is ViewerWindow vw) ExitCode = vw.ExitCode;
        };
        win.Show();
    }
}

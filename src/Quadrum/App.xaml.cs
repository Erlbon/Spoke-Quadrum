using System.Net.Sockets;
using System.Runtime.InteropServices;
using System.Windows;
using Quadrum.Core;
using Quadrum.Host;
using Quadrum.UI;
using Roda.Common;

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
        RodaLanguage.Start(Resources);
        RodaErrors.Catch(this, "Quadrum", RodaLanguage.Norwegian);

        if (string.IsNullOrWhiteSpace(_options.ConfigDir)) _options.ConfigDir = RodaSettings.ProgramFolder("Quadrum", _options.ResolveConfigDir());

        bool dark = _options.ParsedTheme is { } theme ? theme == ViewerTheme.Dark : RodaSettings.IsDark;
        string themeUri = dark ? "Themes/Dark.xaml" : "Themes/MetalLight.xaml";
        foreach (string uri in new[] { themeUri, "Themes/Controls.xaml" })
            Resources.MergedDictionaries.Add(new ResourceDictionary { Source = new Uri(uri, UriKind.Relative) });

        Window win;
        try
        {
            win = _options.RunMode switch
            {
                QuadrumRunMode.Start => new StartWindow(new UsedComputers(_options.ResolveConfigDir())),
                QuadrumRunMode.Host => new HostStatusWindow(_options),
                _ => new ViewerWindow(_options),
            };
        }
        catch (SocketException ex) when (_options.RunMode == QuadrumRunMode.Host)
        {
            AllowSetForegroundWindow(-1 /* any program: the one that shares */);
            if (ex.SocketErrorCode == SocketError.AddressAlreadyInUse && SharingPipe.Ask(SharingPipe.NameFor(service: false), "show") != null)
            {
                Shutdown(); // it is shared already, and that window came to the front
                return;
            }
            RodaQuestion.Tell(null, QuadrumHostServer.PortErrorText(_options.Port, ex), "Quadrum", RodaQuestion.Warning);
            ExitCode = QuadrumExitCodes.ConnectFailed;
            Shutdown();
            return;
        }
        MainWindow = win;
        if (win is ViewerWindow) WindowPlace.Remember(win, "Quadrum");
        win.Closed += (_, _) =>
        {
            if (win is ViewerWindow vw) ExitCode = vw.ExitCode;
        };
        win.Show();
    }

    [DllImport("user32.dll")]
    private static extern bool AllowSetForegroundWindow(int processId);

    // Windows shuts down or signs out. Closing the window here would wait for the Remote Desktop sign-in dialog, which nobody answers.
    protected override void OnSessionEnding(SessionEndingCancelEventArgs e) => Environment.Exit(QuadrumExitCodes.NormalClose);
}

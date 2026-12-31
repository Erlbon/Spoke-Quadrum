using System.Windows;
using Quadrum.Core;
using Quadrum.Service;
using Roda.Common;

namespace Quadrum;

public static class Program
{
    [STAThread]
    public static int Main(string[] args)
    {
        var (options, error) = SessionLaunchParser.Parse(args);
        if (options == null)
        {
            RodaLanguage.Start(new ResourceDictionary());
            MessageBox.Show( // the look is not loaded yet
                RodaLanguage.Text(error ?? "Quadrum needs a session to open (for example: Quadrum.exe --protocol rdp --host 192.168.1.20)."),
                "Spoke-Quadrum",
                MessageBoxButton.OK,
                MessageBoxImage.Information);
            return QuadrumExitCodes.InvalidArguments;
        }

        switch (options.RunMode)
        {
            case QuadrumRunMode.Service:
                return QuadrumWindowsService.RunServiceDispatcher();
            case QuadrumRunMode.ServiceHost:
                return QuadrumServiceHostWorker.Run(options);
            case QuadrumRunMode.InstallService:
                return QuadrumServiceManager.RunCliInstall(options.Port);
            case QuadrumRunMode.UninstallService:
                return QuadrumServiceManager.RunCliUninstall();
            case QuadrumRunMode.StartService:
                return QuadrumServiceManager.RunCliStart();
            case QuadrumRunMode.StopService:
                return QuadrumServiceManager.RunCliStop();
        }

        var app = new App(options);
        app.InitializeComponent();
        app.Run();
        return app.ExitCode;
    }
}

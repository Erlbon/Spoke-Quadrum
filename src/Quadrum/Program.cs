using System.Windows;
using Quadrum.Core;

namespace Quadrum;

public static class Program
{
    [STAThread]
    public static int Main(string[] args)
    {
        var (options, error) = SessionLaunchParser.Parse(args);
        if (options == null)
        {
            MessageBox.Show(
                error ?? "Quadrum needs a session to open (for example: Quadrum.exe --protocol vnc --host 127.0.0.1 --port 5900).",
                "Spoke-Quadrum",
                MessageBoxButton.OK,
                MessageBoxImage.Information);
            return QuadrumExitCodes.InvalidArguments;
        }

        var app = new App(options);
        app.InitializeComponent();
        app.Run();
        return app.ExitCode;
    }
}

namespace Chalkak;

internal static class Program
{
    [STAThread]
    private static void Main(string[] args)
    {
        // While an update installs, a Chalkak started by hand waits for it rather than holding the files it replaces.
        UpdateInstaller.WaitForInstall();
        bool startInTray = args.Any(arg => string.Equals(arg, StartupRegistration.TrayArgument, StringComparison.OrdinalIgnoreCase));
        using var instance = new Mutex(true, @"Local\Chalkak.Desktop", out bool isFirstInstance);
        if (!isFirstInstance)
        {
            if (!startInTray)
                GlobalShortcuts.RequestHome();
            return;
        }

        ApplicationConfiguration.Initialize();
        using var app = new ChalkakContext();
        if (!startInTray)
            app.ShowHome();
        Application.Run(app);
    }
}

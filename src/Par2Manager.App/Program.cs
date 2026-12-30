using Avalonia;

namespace Par2Manager.App;

internal static class Program
{
    [STAThread]
    public static void Main(string[] args)
    {
        // Tells the Windows installer that the app is running (AppMutex in tools/installer.iss). Not a single-instance
        // guard: several instances may run, each holds it.
        using var running = OperatingSystem.IsWindows() ? new Mutex(false, "Par2Manager.Running") : null;
        BuildAvaloniaApp().StartWithClassicDesktopLifetime(args);
    }

    public static AppBuilder BuildAvaloniaApp() =>
        AppBuilder.Configure<App>()
            .UsePlatformDetect()
            .WithInterFont()
            .LogToTrace();
}

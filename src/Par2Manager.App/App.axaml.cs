using Avalonia;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Markup.Xaml;
using Par2Manager.App.ViewModels;
using Par2Manager.App.Views;

namespace Par2Manager.App;

public sealed class App : Application
{
    public override void Initialize() => AvaloniaXamlLoader.Load(this);

    public override void OnFrameworkInitializationCompleted()
    {
        if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
        {
            var vm = new MainViewModel();
            var window = new MainWindow { DataContext = vm };
            desktop.MainWindow = window;
            desktop.ShutdownRequested += (_, _) => vm.Close();
            // A root on the command line opens at once; otherwise the window shows the start page. Once the window is up:
            // opening a root can ask a question in a dialog owned by it.
            var requested = desktop.Args is { Length: > 0 } a ? a[0] : null;
            window.Opened += Started;
            async void Started(object? sender, EventArgs e)
            {
                window.Opened -= Started;
                await vm.StartAsync(requested);
            }
            _ = vm.Update.CheckAsync();
        }
        base.OnFrameworkInitializationCompleted();
    }
}

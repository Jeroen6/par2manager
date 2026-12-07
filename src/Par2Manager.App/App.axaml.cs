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
            desktop.MainWindow = new MainWindow { DataContext = vm };
            desktop.ShutdownRequested += (_, _) => vm.Close();
            var start = desktop.Args is { Length: > 0 } a ? a[0] : Settings.Load().LastRoot;
            if (start is not null && Directory.Exists(start)) _ = vm.OpenRootAsync(start);
        }
        base.OnFrameworkInitializationCompleted();
    }
}

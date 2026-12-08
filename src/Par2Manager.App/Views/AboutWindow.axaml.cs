using Avalonia.Controls;
using Avalonia.Interactivity;
using Par2Manager.App.ViewModels;

namespace Par2Manager.App.Views;

public sealed partial class AboutWindow : Window
{
    public AboutWindow()
    {
        InitializeComponent();
        DataContext = new AboutViewModel();
    }

    private async void ProjectClick(object? sender, RoutedEventArgs e) =>
        await Launcher.LaunchUriAsync(new Uri(AboutViewModel.ProjectUrl));

    private async void EngineClick(object? sender, RoutedEventArgs e) =>
        await Launcher.LaunchUriAsync(new Uri(AboutViewModel.EngineUrl));

    private async void ComponentClick(object? sender, RoutedEventArgs e)
    {
        if (sender is Button { Tag: string url }) await Launcher.LaunchUriAsync(new Uri(url));
    }

    private void LicensesClick(object? sender, RoutedEventArgs e) => FileManager.Show(AboutViewModel.LicensesFolder, isFolder: true);

    private void CloseClick(object? sender, RoutedEventArgs e) => Close();
}

using Avalonia.Controls;
using Avalonia.Interactivity;
using Par2Manager.App.ViewModels;

namespace Par2Manager.App.Views;

public sealed partial class SettingsWindow : Window
{
    public SettingsWindow() => InitializeComponent();

    private void CancelClick(object? sender, RoutedEventArgs e) => Close(null);

    private void SaveClick(object? sender, RoutedEventArgs e) => Close((DataContext as SettingsViewModel)?.Result());
}

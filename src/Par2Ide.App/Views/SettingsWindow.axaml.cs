using Avalonia.Controls;
using Avalonia.Interactivity;
using Par2Ide.App.ViewModels;

namespace Par2Ide.App.Views;

public sealed partial class SettingsWindow : Window
{
    public SettingsWindow() => InitializeComponent();

    private void CancelClick(object? sender, RoutedEventArgs e) => Close(null);

    private void SaveClick(object? sender, RoutedEventArgs e) => Close((DataContext as SettingsViewModel)?.Result());
}

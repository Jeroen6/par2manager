using Avalonia.Controls;
using Avalonia.Interactivity;
using Par2Manager.App.ViewModels;

namespace Par2Manager.App.Views;

public sealed partial class RepairWindow : Window
{
    public RepairWindow()
    {
        InitializeComponent();
        // Check at once for exact counts; closing the window stops the check.
        Opened += async (_, _) => { if (DataContext is RepairViewModel vm) await vm.CheckAsync(); };
        Closing += (_, _) => (DataContext as RepairViewModel)?.StopCheck();
    }

    private void CancelClick(object? sender, RoutedEventArgs e) => Close(null);

    private void RepairClick(object? sender, RoutedEventArgs e) => Close((DataContext as RepairViewModel)?.Choice());
}

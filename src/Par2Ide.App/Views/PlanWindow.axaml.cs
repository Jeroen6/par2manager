using Avalonia.Controls;
using Avalonia.Interactivity;
using Par2Ide.App.ViewModels;

namespace Par2Ide.App.Views;

public sealed partial class PlanWindow : Window
{
    public PlanWindow() => InitializeComponent();

    private void CancelClick(object? sender, RoutedEventArgs e) => Close(null);

    private void CreateClick(object? sender, RoutedEventArgs e) => Close((DataContext as PlanViewModel)?.Plan);
}

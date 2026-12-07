using Avalonia;
using Avalonia.Controls;
using Avalonia.Data.Converters;
using Avalonia.Interactivity;
using Avalonia.Media;
using Par2Manager.App.ViewModels;

namespace Par2Manager.App.Views;

public sealed partial class PlanWindow : Window
{
    /// <summary>Tree depth (in px) to a left margin.</summary>
    public static readonly IValueConverter IndentToMargin =
        new FuncValueConverter<double, Thickness>(d => new Thickness(d, 0, 0, 0));

    /// <summary>Folders in semibold.</summary>
    public static readonly IValueConverter BoldIf =
        new FuncValueConverter<bool, FontWeight>(b => b ? FontWeight.SemiBold : FontWeight.Normal);

    public PlanWindow()
    {
        InitializeComponent();
        ActualThemeVariantChanged += (_, _) => (DataContext as PlanViewModel)?.Recolour();
    }

    private void CancelClick(object? sender, RoutedEventArgs e) => Close(null);

    private void CreateClick(object? sender, RoutedEventArgs e) => Close((DataContext as PlanViewModel)?.Plan);
}

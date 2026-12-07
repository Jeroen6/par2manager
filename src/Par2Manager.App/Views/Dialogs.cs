using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;

namespace Par2Manager.App.Views;

internal static class Dialogs
{
    /// <summary>A small modal yes/no question.</summary>
    public static async Task<bool> ConfirmAsync(Window owner, string title, string text)
    {
        var yes = new Button { Content = title, Classes = { "primary" }, IsDefault = true };
        var no = new Button { Content = "Cancel", IsCancel = true };
        var dialog = new Window
        {
            Title = title,
            Width = 440,
            SizeToContent = SizeToContent.Height,
            CanResize = false,
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
            Content = new StackPanel
            {
                Margin = new Avalonia.Thickness(20),
                Spacing = 16,
                Children =
                {
                    new TextBlock { Text = text, TextWrapping = TextWrapping.Wrap },
                    new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, HorizontalAlignment = HorizontalAlignment.Right, Children = { no, yes } },
                },
            },
        };
        yes.Click += (_, _) => dialog.Close(true);
        no.Click += (_, _) => dialog.Close(false);
        return await dialog.ShowDialog<bool>(owner);
    }
}

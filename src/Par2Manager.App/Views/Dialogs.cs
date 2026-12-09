using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;

namespace Par2Manager.App.Views;

internal static class Dialogs
{
    /// <summary>A small modal yes/no question.</summary>
    /// <param name="cancelText">The safe answer; with <paramref name="safeIsDefault"/> it is also what Enter picks.</param>
    public static async Task<bool> ConfirmAsync(Window owner, string title, string text, string cancelText = "Cancel",
        bool safeIsDefault = false)
    {
        var yes = new Button { Content = title, Classes = { "primary" }, IsDefault = !safeIsDefault };
        var no = new Button { Content = cancelText, IsCancel = true, IsDefault = safeIsDefault };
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

    /// <summary>
    /// A small modal question with several answers, laid out left to right; returns the index of the one picked.
    /// Escape and closing the window pick <paramref name="cancel"/>; Enter picks <paramref name="primary"/>.
    /// </summary>
    public static async Task<int> ChooseAsync(Window owner, string title, string text, IReadOnlyList<string> answers,
        int primary, int cancel)
    {
        var dialog = new Window
        {
            Title = title,
            Width = 480,
            SizeToContent = SizeToContent.Height,
            CanResize = false,
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
        };
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, HorizontalAlignment = HorizontalAlignment.Right };
        for (int i = 0; i < answers.Count; i++)
        {
            int index = i;
            var button = new Button { Content = answers[i], IsDefault = i == primary, IsCancel = i == cancel };
            if (i == primary) button.Classes.Add("primary");
            button.Click += (_, _) => dialog.Close(index);
            buttons.Children.Add(button);
        }
        dialog.Content = new StackPanel
        {
            Margin = new Avalonia.Thickness(20),
            Spacing = 16,
            Children = { new TextBlock { Text = text, TextWrapping = TextWrapping.Wrap }, buttons },
        };
        return await dialog.ShowDialog<int?>(owner) ?? cancel;
    }
}

using System.Diagnostics;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using Avalonia.Platform.Storage;
using Par2Ide.App.ViewModels;

namespace Par2Ide.App.Views;

public sealed partial class MainWindow : Window
{
    public MainWindow()
    {
        InitializeComponent();
        // Right-click selects the row under the pointer, so the context menu acts on it.
        Tree.AddHandler(PointerPressedEvent, (_, e) =>
        {
            if (!e.GetCurrentPoint(Tree).Properties.IsRightButtonPressed) return;
            if ((e.Source as Visual)?.FindAncestorOfType<TreeViewItem>(includeSelf: true) is { DataContext: NodeViewModel node }
                && DataContext is MainViewModel vm)
                vm.Selected = node;
        }, RoutingStrategies.Tunnel);
        DataContextChanged += (_, _) =>
        {
            if (DataContext is not MainViewModel vm) return;
            vm.PickFolder = PickFolder;
            vm.Confirm = (title, text) => Dialogs.ConfirmAsync(this, title, text);
            vm.ShowRepair = repair => new RepairWindow { DataContext = repair }.ShowDialog<RepairChoice?>(this);
            vm.ConfirmPlan = plan => new PlanWindow { DataContext = plan }.ShowDialog<Core.Planning.CreatePlan?>(this);
            vm.ShowSettings = settings => new SettingsWindow { DataContext = settings }.ShowDialog<Core.Catalog.RootConfig?>(this);
        };
    }

    private async Task<string?> PickFolder()
    {
        var folders = await StorageProvider.OpenFolderPickerAsync(new FolderPickerOpenOptions
        {
            Title = "Open a folder or drive",
            AllowMultiple = false,
        });
        return folders.Count == 0 ? null : folders[0].TryGetLocalPath();
    }

    private async void CopyPath(object? sender, RoutedEventArgs e)
    {
        if (DataContext is MainViewModel { Selected: { } node } && Clipboard is { } clipboard)
            await clipboard.SetTextAsync(node.FullPath);
    }

    private void ShowInFileManager(object? sender, RoutedEventArgs e)
    {
        if (DataContext is not MainViewModel { Selected: { } node }) return;
        var path = node.FullPath;
        try
        {
            if (OperatingSystem.IsWindows())
                Process.Start("explorer.exe", node.IsFolder ? $"\"{path}\"" : $"/select,\"{path}\"");
            else
                Process.Start(new ProcessStartInfo("xdg-open", node.IsFolder ? path : Path.GetDirectoryName(path)!) { UseShellExecute = false });
        }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException) { }
    }
}

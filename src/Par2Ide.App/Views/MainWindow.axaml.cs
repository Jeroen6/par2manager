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
        JobsPanel.Height = Settings.Load().JobsPanelHeight;
        // The grip resizes the jobs panel: dragging up makes it taller. Kept between 90 px and all but 200 px of
        // the window, and remembered.
        double? dragStart = null, startHeight = null;
        JobsGrip.PointerPressed += (_, e) =>
        {
            if (!e.GetCurrentPoint(JobsGrip).Properties.IsLeftButtonPressed) return;
            dragStart = e.GetPosition(this).Y;
            startHeight = JobsPanel.Bounds.Height;
            e.Pointer.Capture(JobsGrip);
            e.Handled = true;
        };
        JobsGrip.PointerMoved += (_, e) =>
        {
            if (dragStart is not { } y0 || startHeight is not { } h0) return;
            JobsPanel.Height = Math.Clamp(h0 + y0 - e.GetPosition(this).Y, 90, Math.Max(90, Bounds.Height - 200));
        };
        JobsGrip.PointerReleased += (_, e) =>
        {
            if (dragStart is null) return;
            dragStart = startHeight = null;
            e.Pointer.Capture(null);
            (Settings.Load() with { JobsPanelHeight = JobsPanel.Height }).Save();
        };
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

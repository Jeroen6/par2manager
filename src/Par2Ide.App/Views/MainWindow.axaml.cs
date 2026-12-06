using System.Diagnostics;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Platform.Storage;
using Par2Ide.App.ViewModels;

namespace Par2Ide.App.Views;

public sealed partial class MainWindow : Window
{
    public MainWindow()
    {
        InitializeComponent();
        DataContextChanged += (_, _) =>
        {
            if (DataContext is not MainViewModel vm) return;
            vm.PickFolder = PickFolder;
            vm.Confirm = (title, text) => Dialogs.ConfirmAsync(this, title, text);
            vm.ConfirmPlan = (plan, planner) =>
                new PlanWindow { DataContext = new PlanViewModel(plan, planner, vm.Media.ToString()) }.ShowDialog<Core.Planning.CreatePlan?>(this);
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

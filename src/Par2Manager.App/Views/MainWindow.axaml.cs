using System.Diagnostics;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Avalonia.Platform.Storage;
using Par2Manager.App.ViewModels;

namespace Par2Manager.App.Views;

public sealed partial class MainWindow : Window
{
    public MainWindow()
    {
        InitializeComponent();
        Closing += OnClosing;
        // Enter opens the most recent root.
        Opened += (_, _) => Dispatcher.UIThread.Post(() =>
        {
            if (StartPage.IsEffectivelyVisible)
                RecentList.ContainerFromIndex(0)?.FindDescendantOfType<Button>()?.Focus(NavigationMethod.Tab);
        }, DispatcherPriority.Background);
        // Job state colours come from code; health icons and diagrams redraw themselves.
        ActualThemeVariantChanged += (_, _) => (DataContext as MainViewModel)?.Jobs?.Recolour();
        RootTitleText.AddHandler(InputElement.DoubleTappedEvent, RootTitleDoubleTapped, RoutingStrategies.Bubble, handledEventsToo: true);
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
            vm.ConfirmStop = (action, text, keep) => Dialogs.ConfirmAsync(this, action, text, keep, safeIsDefault: true);
            vm.ShowRepair = repair => new RepairWindow { DataContext = repair }.ShowDialog<RepairChoice?>(this);
            vm.ConfirmPlan = plan => new PlanWindow { DataContext = plan }.ShowDialog<Core.Planning.CreatePlan?>(this);
            vm.ConfirmOpenAnyway = text => Dialogs.ConfirmAsync(this, "Open anyway", text, "Cancel", safeIsDefault: true);
            vm.ShowSettings = settings => new SettingsWindow { DataContext = settings }.ShowDialog<Core.Catalog.RootConfig?>(this);
            vm.ScrollToNode = ScrollToNode;
            // Each opened root gets a new job list.
            vm.PropertyChanged += (_, e) => { if (e.PropertyName == nameof(MainViewModel.Jobs)) WatchJobs(vm.Jobs); };
            WatchJobs(vm.Jobs);
        };
    }

    private JobsViewModel? _watchedJobs;

    private void WatchJobs(JobsViewModel? jobs)
    {
        if (_watchedJobs is not null) _watchedJobs.JobStarted -= FollowRunningJob;
        _watchedJobs = jobs;
        if (jobs is not null) jobs.JobStarted += FollowRunningJob;
    }

    /// <summary>
    /// A job started: scroll the job list so the first running job is at the top, with the queue below it. Left alone
    /// while the pointer is over the list, so it does not jump away from what the user is reading. Posted at
    /// background priority so the rows have been laid out.
    /// </summary>
    private void FollowRunningJob(JobViewModel _)
    {
        Dispatcher.UIThread.Post(() =>
        {
            if (JobsScroll.IsPointerOver || _watchedJobs?.FirstRunning is not { } first) return;
            if (JobsList.ContainerFromItem(first) is not Control row || row.TranslatePoint(default, JobsList) is not { } top) return;
            JobsScroll.Offset = new Vector(0, Math.Max(0, top.Y));
        }, DispatcherPriority.Background);
    }

    /// <summary>Scrolls the tree to a node and focuses its row, so the arrow keys go on from there. Posted at background
    /// priority: the rows of folders that were just expanded exist only after the next layout.</summary>
    private void ScrollToNode(NodeViewModel node) =>
        Dispatcher.UIThread.Post(() =>
        {
            if (Tree.TreeContainerFromItem(node) is not { } row) return;
            row.Focus();
            row.BringIntoView();
        }, DispatcherPriority.Background);

    private async void AboutClick(object? sender, RoutedEventArgs e) => await new AboutWindow().ShowDialog(this);

    private async void UpdateClick(object? sender, RoutedEventArgs e)
    {
        if (DataContext is MainViewModel { Update.ReleasesPage: { } page }) await Launcher.LaunchUriAsync(page);
    }

    /// <summary>Set once the user agreed to stop the jobs; the next close goes through.</summary>
    private bool _closeAgreed;

    /// <summary>The question is open: another close request (taskbar, Alt+F4) does not ask twice.</summary>
    private bool _asking;

    /// <summary>Quitting with jobs running or queued asks first (the safe answer, keep running, is the default). A system
    /// shutdown cannot be held up: the jobs are stopped and the window closes.</summary>
    private async void OnClosing(object? sender, WindowClosingEventArgs e)
    {
        if (_closeAgreed || DataContext is not MainViewModel { HasActiveJobs: true } vm) return;
        if (e.CloseReason == WindowCloseReason.OSShutdown)
        {
            vm.StopJobsNow();
            return;
        }
        e.Cancel = true;
        if (_asking) return;
        _asking = true;
        try
        {
            if (!await vm.ConfirmStopJobsAsync("Stop jobs and quit", "Quitting")) return;
        }
        finally
        {
            _asking = false;
        }
        _closeAgreed = true;
        Close();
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
        if (DataContext is MainViewModel { Selected: { } node }) FileManager.Show(node.FullPath, node.IsFolder);
    }

    /// <summary>Double-click on the root name in the header. Registered with handledEventsToo: the text block
    /// handles the presses itself to select a word.</summary>
    private void RootTitleDoubleTapped(object? sender, TappedEventArgs e)
    {
        if (DataContext is MainViewModel { RootPath: { Length: > 0 } root }) FileManager.Show(root, isFolder: true);
    }
}

/// <summary>Opens a folder, or the folder of a file with the file selected (Windows), in the system file manager.</summary>
public static class FileManager
{
    public static void Show(string path, bool isFolder)
    {
        try
        {
            if (OperatingSystem.IsWindows())
                Process.Start("explorer.exe", isFolder ? $"\"{path}\"" : $"/select,\"{path}\"");
            else
                Process.Start(new ProcessStartInfo("xdg-open", isFolder ? path : Path.GetDirectoryName(path)!) { UseShellExecute = false });
        }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException) { }
    }
}

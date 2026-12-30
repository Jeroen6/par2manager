using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Par2Manager.Catalog.Sqlite;
using Par2Manager.Core.Catalog;
using Par2Manager.Core.Engine;
using Par2Manager.Core.Indexing;
using Par2Manager.Core.Jobs;
using Par2Manager.Core.Operations;
using Par2Manager.Core.Planning;

namespace Par2Manager.App.ViewModels;

/// <summary>
/// The main window: one open root, its tree, the selected node's details, and the running job.
/// Long work runs off the UI thread; one job at a time (one queue per disk, and a window shows one root).
/// </summary>
public sealed partial class MainViewModel : ObservableObject
{
    private const string NoRoot = "No root open";

    private CatalogFolder? _catalog;
    private RootIndex? _index;
    private CancellationTokenSource? _cts;
    private JobQueue? _queue;
    private bool _reindexAfterJobs;

    /// <summary>Per-job refreshes run one at a time, each on the index the previous one left.</summary>
    private readonly SemaphoreSlim _refreshGate = new(1, 1);

    /// <summary>Raised by every full index; a refresh started on an older index is dropped.</summary>
    private int _indexGeneration;

    /// <summary>The job list of the open root.</summary>
    [ObservableProperty] private JobsViewModel? _jobs;

    [ObservableProperty] private string? _rootPath;
    [ObservableProperty] private string _rootTitle = NoRoot;
    [ObservableProperty, NotifyPropertyChangedFor(nameof(MenuCanVerify), nameof(MenuCanRepair), nameof(MenuCanCreate))]
    private NodeViewModel? _selected;

    [ObservableProperty, NotifyPropertyChangedFor(nameof(CanAct), nameof(MenuCanVerify), nameof(MenuCanRepair), nameof(MenuCanCreate))]
    private bool _isBusy;
    [ObservableProperty] private string _status = "Open a folder or drive to see its parity.";
    [ObservableProperty] private double _progress;
    [ObservableProperty] private bool _progressKnown;
    [ObservableProperty] private string _catalogInfo = "";
    [ObservableProperty] private StorageMedia _media;
    [ObservableProperty] private string _parallel = "Auto";

    /// <summary>The "new version available" icon in the header.</summary>
    public UpdateViewModel Update { get; } = new();

    public ObservableCollection<NodeViewModel> Nodes { get; } = [];

    /// <summary>The start page, shown while no root is open: roots opened before, newest first.</summary>
    public ObservableCollection<RecentRootViewModel> Recent { get; } = [];
    public bool HasRecent => Recent.Count > 0;

    public IReadOnlyList<StorageMedia> MediaChoices { get; } = Enum.GetValues<StorageMedia>();

    /// <summary>"Auto" follows the medium (2 on an SSD, else 1); a number overrides it for this root.</summary>
    public IReadOnlyList<string> ParallelChoices { get; } = ["Auto", "1", "2", "3", "4", "6", "8"];

    public bool MenuCanVerify => CanAct && Selected?.CanVerify == true;
    public bool MenuCanRepair => CanAct && Selected?.CanRepair == true;
    public bool MenuCanCreate => CanAct && Selected?.CanCreate == true;

    public bool HasRoot => _catalog is not null;
    public bool CanAct => HasRoot && !IsBusy;

    /// <summary>Set by the window: shows the plan and returns the confirmed plan, or null.</summary>
    public Func<PlanViewModel, Task<CreatePlan?>>? ConfirmPlan { get; set; }

    /// <summary>Shows the settings of the open root; null when cancelled.</summary>
    public Func<SettingsViewModel, Task<RootConfig?>>? ShowSettings { get; set; }

    /// <summary>Set by the window: asks a yes/no question.</summary>
    public Func<string, string, Task<bool>>? Confirm { get; set; }

    /// <summary>Set by the window: asks before stopping jobs (action, text, the safe answer, which is the default).</summary>
    public Func<string, string, string, Task<bool>>? ConfirmStop { get; set; }

    /// <summary>Shows the repair dialog; null when cancelled.</summary>
    public Func<RepairViewModel, Task<RepairChoice?>>? ShowRepair { get; set; }

    /// <summary>Set by the window: the root is held by another instance; true opens it anyway.</summary>
    public Func<string, Task<bool>>? ConfirmOpenAnyway { get; set; }

    /// <summary>Set by the window: lets the user pick a folder.</summary>
    public Func<Task<string?>>? PickFolder { get; set; }

    public MainViewModel() => LoadRecent();

    private Par2Engine? Engine() => Par2Engine.Locate(Settings.Load().EnginePath);

    [RelayCommand]
    private async Task OpenRoot()
    {
        if (PickFolder is null || await PickFolder() is not { } path) return;
        await OpenRootAsync(path);
    }

    /// <summary>
    /// At start: a root given on the command line opens at once; otherwise the start page offers the recent
    /// roots. None is opened unasked (another instance may be working in it, or the user wants another disk).
    /// </summary>
    public async Task StartAsync(string? requested)
    {
        if (requested is not null)
        {
            if (Directory.Exists(requested)) await OpenRootAsync(requested);
            else Status = $"{requested} was not found. Open a folder or drive to see its parity.";
            return;
        }
        // Nothing is opened unasked: the start page lists the recent roots.
    }

    /// <summary>Fills the start page from the settings, then marks the roots that are not there now.</summary>
    private void LoadRecent()
    {
        Recent.Clear();
        foreach (var root in Settings.Load().Recent()) Recent.Add(new RecentRootViewModel(root, RootName(root.Path)));
        OnPropertyChanged(nameof(HasRecent));
        foreach (var root in Recent) _ = root.CheckAsync();
    }

    [RelayCommand]
    private async Task OpenRecent(RecentRootViewModel root)
    {
        if (IsBusy) return;
        if (await root.CheckAsync()) await OpenRootAsync(root.Path);
        else Status = $"{root.Path} is not available. Connect the disk or share and try again.";
    }

    /// <summary>Takes a root off the list; nothing on the disk changes.</summary>
    [RelayCommand]
    private void ForgetRecent(RecentRootViewModel root)
    {
        Settings.Load().WithoutRecent(root.Path).Save();
        Recent.Remove(root);
        OnPropertyChanged(nameof(HasRecent));
    }

    public async Task OpenRootAsync(string path)
    {
        if (IsBusy) return;
        if (!await ConfirmStopJobsAsync("Stop jobs and open", "Opening another root")) return;
        Close();
        // A root held by another instance asks once whether to open it anyway (a lock left by a dropped computer).
        RootInUseException? inUse = await OpenCatalogAsync(path, withoutLock: false);
        if (inUse is not null && ConfirmOpenAnyway is not null && await ConfirmOpenAnyway(OpenAnywayText(inUse)))
            await OpenCatalogAsync(path, withoutLock: true);
    }

    private static string OpenAnywayText(RootInUseException e) =>
        e.Message + "\n\nOpen anyway only when that instance is no longer running, for example when its computer dropped "
        + "off the network and the share still holds its lock. Until it is closed, nothing keeps the two apart.";

    /// <summary>Opens and indexes a root; returns the exception when another instance holds it.</summary>
    private async Task<RootInUseException?> OpenCatalogAsync(string path, bool withoutLock)
    {
        RootInUseException? inUse = null;
        await Run($"Opening {path}", async ct =>
        {
            CatalogFolder catalog;
            try
            {
                catalog = await Task.Run(() => CatalogFolder.Open(path, new SqliteCatalogStoreFactory(), withoutLock: withoutLock), ct);
            }
            catch (RootInUseException e)
            {
                inUse = e;
                Status = $"{path} is open in another Par2 Manager.";
                return;
            }
            _catalog = catalog;
            RootPath = catalog.RootPath;
            Media = catalog.Config.Media;
            Parallel = catalog.Config.ParallelJobs?.ToString() ?? "Auto";
            CatalogInfo = catalog.OpenState switch
            {
                CatalogOpenState.RestoredFromBackup => "Catalog was damaged and has been restored from its backup.",
                CatalogOpenState.RebuiltFromLog => "Catalog was rebuilt; verify history replayed from events.jsonl.",
                _ when catalog.IsUnlocked => "Opened anyway: another Par2 Manager may still be working in this root.",
                _ => catalog.IsFallbackLocation ? $"Root is read-only; catalog kept in {catalog.Directory}." : "",
            };
            Settings.Load().WithOpened(catalog.RootPath).Save();
            LoadRecent(); // for when this root closes without another one opening
            // One queue per root: the root is one disk or server (doc/spec.md, Concurrency).
            _queue = new JobQueue(() => _catalog?.Config.EffectiveParallelJobs ?? 1);
            Jobs = new JobsViewModel(_queue, OnJobFinished, ShowInTree);
            OnPropertyChanged(nameof(HasRoot));
            OnPropertyChanged(nameof(CanAct));
            await ReindexCore(ct);
        });
        return inUse;
    }

    [RelayCommand]
    private Task Reindex() => _catalog is null ? Task.CompletedTask : Run("Indexing", ReindexCore);

    private async Task ReindexCore(CancellationToken ct)
    {
        if (_catalog is null) return;
        Status = $"Indexing {_catalog.RootPath}";
        var catalog = _catalog;
        _index = await Task.Run(() => catalog.Index(ct), ct);
        _indexGeneration++;
        RebuildTree();
        Status = $"Indexed {_index.Files.Count:N0} files and {_index.Sets.Count:N0} sets in {_index.Duration.TotalSeconds:0.0} s";
    }

    private void RebuildTree()
    {
        if (_catalog is null || _index is null) return;
        var keepPath = Selected?.RelPath;
        var expanded = new HashSet<string>(Flatten(Nodes).Where(n => n.IsExpanded).Select(n => n.RelPath));
        var ctx = _catalog.HealthContext();
        var tree = CoverageTree.Build(_index, ctx);
        var root = NodeViewModel.FromTree(tree, _index, ctx, RootName(_catalog.RootPath));
        foreach (var n in Flatten([root]).Where(n => expanded.Contains(n.RelPath))) n.IsExpanded = true;
        Nodes.Clear();
        Nodes.Add(root);
        RootTitle = RootDisplayName(_catalog.RootPath);
        Selected = Flatten(Nodes).FirstOrDefault(n => n.RelPath == keepPath) ?? root;
    }

    /// <summary>Set by the window: scrolls the tree to a node whose parents have just been expanded.</summary>
    public Action<NodeViewModel>? ScrollToNode { get; set; }

    /// <summary>
    /// Selects what a job works on: its data file, or the folder of a set with several files. When that is not in the
    /// tree (any more), the nearest folder above it.
    /// </summary>
    private void ShowInTree(Job job)
    {
        if (_index is null || Nodes.Count == 0) return;
        var path = ParityJobs.PlaceInTree(job, _index);
        var node = Nodes[0];
        while (node.RelPath != path)
        {
            var next = node.Children.FirstOrDefault(c =>
                c.RelPath == path || (c.IsFolder && path.StartsWith(c.RelPath + "/", StringComparison.Ordinal)));
            if (next is null) break;
            node.IsExpanded = true;
            node = next;
        }
        Selected = node;
        ScrollToNode?.Invoke(node);
    }

    private static IEnumerable<NodeViewModel> Flatten(IEnumerable<NodeViewModel> nodes) =>
        nodes.SelectMany(n => new[] { n }.Concat(Flatten(n.Children)));

    private static string RootName(string path)
    {
        var name = Path.GetFileName(Path.TrimEndingDirectorySeparator(path));
        return string.IsNullOrEmpty(name) ? path : name;
    }

    private static string RootDisplayName(string path)
    {
        var name = Path.GetFileName(Path.TrimEndingDirectorySeparator(path));
        return string.IsNullOrEmpty(name) ? path : $"{name}  ({path})";
    }

    partial void OnMediaChanged(StorageMedia value)
    {
        if (_catalog is not null && _catalog.Config.Media != value)
            _catalog.UpdateConfig(_catalog.Config with { Media = value });
    }

    partial void OnParallelChanged(string value)
    {
        int? jobs = int.TryParse(value, out var n) ? n : null;
        if (_catalog is not null && _catalog.Config.ParallelJobs != jobs)
            _catalog.UpdateConfig(_catalog.Config with { ParallelJobs = jobs });
    }

    [RelayCommand]
    private Task RunAction() => Selected?.Action switch
    {
        NodeAction.Verify => Verify(Selected.RelPath),
        NodeAction.Repair => Repair(Selected.RelPath),
        NodeAction.CreateParity => CreateParity(Selected.RelPath),
        _ => Task.CompletedTask,
    };

    [RelayCommand]
    private Task VerifyAll() => Verify("");

    // Context menu: act on the selected node (right-click selects first).
    [RelayCommand]
    private Task VerifySelected() => Selected is { CanVerify: true } n ? Verify(n.RelPath) : Task.CompletedTask;

    [RelayCommand]
    private Task RepairSelected() => Selected is { CanRepair: true } n ? Repair(n.RelPath) : Task.CompletedTask;

    [RelayCommand]
    private Task CreateSelected() => Selected is { CanCreate: true } n ? CreateParity(n.RelPath) : Task.CompletedTask;

    [RelayCommand]
    private async Task OpenSettings()
    {
        if (_catalog is null || ShowSettings is null || IsBusy) return;
        var before = _catalog.Config;
        if (await ShowSettings(new SettingsViewModel(before, RootTitle)) is not { } after) return;
        _catalog.UpdateConfig(after);
        Media = after.Media;
        Parallel = after.ParallelJobs?.ToString() ?? "Auto";
        if (!after.ExcludedNames.SequenceEqual(before.ExcludedNames, StringComparer.Ordinal))
            await Run("Indexing", ReindexCore); // other files need parity now
        else
            RebuildTree(); // the verify interval decides what is overdue
        Status = "Settings saved.";
    }

    [RelayCommand]
    private void ExpandAll() => SetExpanded(Selected, true);

    [RelayCommand]
    private void CollapseAll() => SetExpanded(Selected, false);

    private static void SetExpanded(NodeViewModel? node, bool expanded)
    {
        if (node is null) return;
        foreach (var n in Flatten([node]).Where(n => n.IsFolder)) n.IsExpanded = expanded;
    }

    [RelayCommand]
    private Task ProtectAll() => CreateParity("");

    [RelayCommand]
    private void Cancel() => _cts?.Cancel();

    /// <summary>Queues a verify per set under a path; the queue runs as many at a time as the root allows.</summary>
    private Task Verify(string relPath)
    {
        if (Ready() is not { } engine) return Task.CompletedTask;
        var sets = VerifyService.SetsUnder(_index!, relPath);
        foreach (var set in sets) _queue!.Verify(_catalog!, engine, set, _index);
        Queued(sets.Count, "verify", "verifies");
        return Task.CompletedTask;
    }

    /// <summary>Opens the repair dialog (which checks the sets first), then queues a repair per chosen set.</summary>
    private async Task Repair(string relPath)
    {
        if (Ready() is not { } engine) return;
        var sets = RepairAssessor.DamagedSetsUnder(_index!, relPath, _catalog!.Store.LatestVerifies());
        if (sets.Count == 0) { Status = "Nothing known to be damaged here; verify first."; return; }
        if (ShowRepair is null) return;
        var dialog = new RepairViewModel(_catalog, engine, sets, _index);
        var choice = await ShowRepair(dialog);
        // The check may have confirmed renames: re-read the sets' folders so those files show under their new names.
        if (dialog.Checked) await RefreshFolders(sets.SelectMany(ParityJobs.Folders).Distinct().ToList(), "the check");
        if (choice is null || choice.Sets.Count == 0) { Status = "Repair cancelled."; return; }
        foreach (var set in choice.Sets) _queue!.Repair(_catalog, engine, set, choice.KeepOriginals, _index);
        Queued(choice.Sets.Count, "repair", "repairs");
    }

    /// <summary>Plans (with the preview), then queues a create per planned set.</summary>
    private async Task CreateParity(string relPath)
    {
        if (Ready() is not { } engine) return;
        var config = _catalog!.Config;
        bool Exists(string rel) => File.Exists(Path.Combine(_catalog.RootPath, rel));
        var options = PlanOptions.From(config);
        if (!_index!.Uncovered.Any(f => relPath.Length == 0 || f.RelPath == relPath || f.RelPath.StartsWith(relPath + "/", StringComparison.Ordinal)))
        {
            Status = "Every file here already has parity.";
            return;
        }
        CreatePlan? plan = new CreatePlanner(config, Exists).Plan(_index, relPath, options);
        if (ConfirmPlan is not null)
        {
            var preview = new PlanViewModel(_index, relPath, config, Exists, options, Media.ToString());
            plan = await ConfirmPlan(preview);
            if (plan is null) { Status = "Create cancelled."; return; }
        }

        if (new CreateService(_catalog, engine).SpaceLeftAfter(plan) is < 0 and var left)
        {
            Status = $"Not enough free space for this plan: {NodeViewModel.Bytes(-left)} short.";
            return;
        }
        foreach (var set in plan.Sets) _queue!.Create(_catalog, engine, set, plan);
        Queued(plan.Sets.Count, "create", "creates");
    }

    /// <summary>The engine, when a root is open and indexed; otherwise says why not.</summary>
    private Par2Engine? Ready()
    {
        if (_catalog is null || _index is null || _queue is null) return null;
        if (Engine() is { } engine) return engine;
        Status = "The par2 engine was not found. Build it with tools/build-par2, or set its path in settings.json.";
        return null;
    }

    private void Queued(int count, string one, string many)
    {
        if (count == 0) { Status = "No par2 sets here."; return; }
        Status = $"Queued {count} {(count == 1 ? one : many)}.";
        Jobs!.IsOpen = true;
    }

    /// <summary>
    /// A job ended. A verify only changes health, so the tree is rebuilt. A create or repair changes files: the
    /// folders it wrote to are re-read at once so the tree shows the result, and the whole root is re-indexed once
    /// no create or repair is left in the queue.
    /// </summary>
    private void OnJobFinished(Job job)
    {
        if (job.Kind == JobKind.Verify)
        {
            // A verify that handed par2 possible renames re-reads the set's folders, so confirmed renames show.
            if (job.Touches.Count > 0) _ = RefreshAfter(job);
            else RebuildTree();
            return;
        }
        if (job.Touches.Count > 0) _ = RefreshAfter(job);
        _reindexAfterJobs = true;
        if (_queue is not null && !_queue.Jobs.Any(j => !j.IsFinished && j.IsExclusive) && !IsBusy)
        {
            _reindexAfterJobs = false;
            _ = Run("Indexing", ReindexCore);
        }
    }

    private Task RefreshAfter(Job job) => RefreshFolders(job.Touches, job.Title);

    /// <summary>Re-reads a few folders and redraws the tree (see <see cref="CatalogFolder.Refresh"/>).</summary>
    private async Task RefreshFolders(IReadOnlyList<string> folders, string after)
    {
        await _refreshGate.WaitAsync();
        try
        {
            if (_catalog is not { } catalog || _index is not { } index) return;
            int generation = _indexGeneration;
            var refreshed = await Task.Run(() => catalog.Refresh(index, folders));
            if (generation != _indexGeneration || !ReferenceEquals(catalog, _catalog)) return; // a full index came first
            _index = refreshed;
            RebuildTree();
        }
        catch (Exception e)
        {
            Status = $"Could not update the tree after {after}: {e.Message}";
        }
        finally
        {
            _refreshGate.Release();
        }
    }

    private async Task Run(string what, Func<CancellationToken, Task> work)
    {
        if (IsBusy) return;
        IsBusy = true;
        ProgressKnown = false;
        Progress = 0;
        _cts = new CancellationTokenSource();
        try
        {
            await work(_cts.Token);
        }
        catch (OperationCanceledException)
        {
            // The engine process is killed; the set being worked on gets no record.
            Status = $"{what} cancelled.";
        }
        catch (Exception e)
        {
            _catalog?.MarkUnhealthy();
            Status = $"{what} failed: {e.Message}";
        }
        finally
        {
            IsBusy = false;
            ProgressKnown = false;
            _cts.Dispose();
            _cts = null;
        }
        // A create or repair finished while indexing: index once more.
        if (_reindexAfterJobs && _queue is not null && !_queue.Jobs.Any(j => !j.IsFinished && j.IsExclusive))
        {
            _reindexAfterJobs = false;
            await Run("Indexing", ReindexCore);
        }
    }

    /// <summary>How long stopping jobs may take: the engine is killed at once, a cancelled create then removes its
    /// partial par2 files.</summary>
    private static readonly TimeSpan StopTimeout = TimeSpan.FromSeconds(15);

    /// <summary>Jobs are running or queued for this root.</summary>
    public bool HasActiveJobs => _queue is { IsIdle: false };

    /// <summary>
    /// Asks before something that stops this root's jobs (quitting, opening another root). When the user agrees, the
    /// jobs are cancelled and awaited, so a cancelled create gets to remove its partial par2 files before the catalog
    /// closes. True when there were no jobs or they have been stopped; false when the user keeps them running.
    /// </summary>
    public async Task<bool> ConfirmStopJobsAsync(string action, string what)
    {
        if (_queue is not { IsIdle: false } queue) return true;
        if (ConfirmStop is null || !await ConfirmStop(action, StopJobsText(queue, what), "Keep running")) return false;
        Status = "Stopping jobs…";
        queue.CancelAll();
        try { await queue.WhenIdleAsync().WaitAsync(StopTimeout); }
        catch (TimeoutException) { }
        return true;
    }

    /// <summary>The system is shutting down and the window cannot ask: stop the jobs and give them a moment to clean up.</summary>
    public void StopJobsNow()
    {
        if (_queue is not { } queue) return;
        queue.CancelAll();
        var until = DateTime.UtcNow + StopTimeout;
        while (!queue.IsIdle && DateTime.UtcNow < until) Thread.Sleep(50);
    }

    private static string StopJobsText(JobQueue queue, string what)
    {
        var active = queue.Jobs.Where(j => !j.IsFinished).ToList();
        int running = active.Count(j => j.State == JobState.Running), queued = active.Count - running;
        string Jobs(int n) => n == 1 ? "1 job" : $"{n} jobs";
        var count = (running, queued) switch
        {
            (> 0, > 0) => $"{Jobs(running)} running and {queued} queued",
            (> 0, _) => $"{Jobs(running)} running",
            _ => $"{Jobs(queued)} queued",
        };
        var text = $"{count} for this root. {what} stops them. Nothing is recorded for a stopped job; it can simply run "
            + "again, and a stopped create removes its partial par2 files.";
        if (active.Any(j => j.Kind == JobKind.Repair && j.State == JobState.Running))
            text += "\n\nA repair is running. Stopped halfway, it can leave an incomplete file, with the damaged original "
                + "kept next to it as <name>.1; run the repair again to finish it.";
        return text;
    }

    /// <summary>Closes the root; a healthy catalog is backed up.</summary>
    public void Close()
    {
        _cts?.Cancel();
        _queue?.Dispose(); // cancels queued and running jobs
        _queue = null;
        Jobs = null;
        _catalog?.Dispose();
        _catalog = null;
        _index = null;
        Nodes.Clear();
        Selected = null;
        RootPath = null;
        RootTitle = NoRoot;
        CatalogInfo = "";
        OnPropertyChanged(nameof(HasRoot));
        OnPropertyChanged(nameof(CanAct));
    }
}

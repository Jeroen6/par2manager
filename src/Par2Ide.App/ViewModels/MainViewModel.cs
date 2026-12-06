using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Par2Ide.Catalog.Sqlite;
using Par2Ide.Core.Catalog;
using Par2Ide.Core.Engine;
using Par2Ide.Core.Indexing;
using Par2Ide.Core.Operations;
using Par2Ide.Core.Planning;

namespace Par2Ide.App.ViewModels;

/// <summary>
/// The main window: one open root, its tree, the selected node's details, and the running job.
/// Long work runs off the UI thread; one job at a time (one queue per disk, and a window shows one root).
/// </summary>
public sealed partial class MainViewModel : ObservableObject
{
    private ParideFolder? _paride;
    private RootIndex? _index;
    private CancellationTokenSource? _cts;

    [ObservableProperty] private string? _rootPath;
    [ObservableProperty] private string _rootTitle = "No root open";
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

    public ObservableCollection<NodeViewModel> Nodes { get; } = [];
    public IReadOnlyList<StorageMedia> MediaChoices { get; } = Enum.GetValues<StorageMedia>();

    /// <summary>"Auto" follows the medium (2 on an SSD, else 1); a number overrides it for this root.</summary>
    public IReadOnlyList<string> ParallelChoices { get; } = ["Auto", "1", "2", "3", "4", "6", "8"];

    public bool MenuCanVerify => CanAct && Selected?.CanVerify == true;
    public bool MenuCanRepair => CanAct && Selected?.CanRepair == true;
    public bool MenuCanCreate => CanAct && Selected?.CanCreate == true;

    public bool HasRoot => _paride is not null;
    public bool CanAct => HasRoot && !IsBusy;

    /// <summary>Set by the window: shows the plan and returns the confirmed plan, or null.</summary>
    public Func<PlanViewModel, Task<CreatePlan?>>? ConfirmPlan { get; set; }

    /// <summary>Shows the settings of the open root; null when cancelled.</summary>
    public Func<SettingsViewModel, Task<RootConfig?>>? ShowSettings { get; set; }

    /// <summary>Set by the window: asks a yes/no question.</summary>
    public Func<string, string, Task<bool>>? Confirm { get; set; }

    /// <summary>Shows the repair dialog; null when cancelled.</summary>
    public Func<RepairViewModel, Task<RepairChoice?>>? ShowRepair { get; set; }

    /// <summary>Set by the window: lets the user pick a folder.</summary>
    public Func<Task<string?>>? PickFolder { get; set; }

    private Par2Engine? Engine() => Par2Engine.Locate(Settings.Load().EnginePath);

    [RelayCommand]
    private async Task OpenRoot()
    {
        if (PickFolder is null || await PickFolder() is not { } path) return;
        await OpenRootAsync(path);
    }

    public async Task OpenRootAsync(string path)
    {
        if (IsBusy) return;
        Close();
        await Run($"Opening {path}", async ct =>
        {
            var paride = await Task.Run(() => ParideFolder.Open(path, new SqliteCatalogStoreFactory()), ct);
            _paride = paride;
            RootPath = paride.RootPath;
            Media = paride.Config.Media;
            Parallel = paride.Config.ParallelJobs?.ToString() ?? "Auto";
            CatalogInfo = paride.OpenState switch
            {
                CatalogOpenState.RestoredFromBackup => "Catalog was damaged and has been restored from its backup.",
                CatalogOpenState.RebuiltFromLog => "Catalog was rebuilt; verify history replayed from events.jsonl.",
                _ => paride.IsFallbackLocation ? $"Root is read-only; catalog kept in {paride.Directory}." : "",
            };
            (Settings.Load() with { LastRoot = paride.RootPath }).Save();
            OnPropertyChanged(nameof(HasRoot));
            OnPropertyChanged(nameof(CanAct));
            await ReindexCore(ct);
        });
    }

    [RelayCommand]
    private Task Reindex() => _paride is null ? Task.CompletedTask : Run("Indexing", ReindexCore);

    private async Task ReindexCore(CancellationToken ct)
    {
        if (_paride is null) return;
        Status = $"Indexing {_paride.RootPath}";
        _index = await Task.Run(_paride.Index, ct);
        RebuildTree();
        Status = $"Indexed {_index.Files.Count:N0} files and {_index.Sets.Count:N0} sets in {_index.Duration.TotalSeconds:0.0} s";
    }

    private void RebuildTree()
    {
        if (_paride is null || _index is null) return;
        var keepPath = Selected?.RelPath;
        var expanded = new HashSet<string>(Flatten(Nodes).Where(n => n.IsExpanded).Select(n => n.RelPath));
        var ctx = _paride.HealthContext();
        var tree = CoverageTree.Build(_index, ctx);
        var root = NodeViewModel.FromTree(tree, _index, ctx, RootName(_paride.RootPath));
        foreach (var n in Flatten([root]).Where(n => expanded.Contains(n.RelPath))) n.IsExpanded = true;
        Nodes.Clear();
        Nodes.Add(root);
        RootTitle = RootDisplayName(_paride.RootPath);
        Selected = Flatten(Nodes).FirstOrDefault(n => n.RelPath == keepPath) ?? root;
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
        if (_paride is not null && _paride.Config.Media != value)
            _paride.UpdateConfig(_paride.Config with { Media = value });
    }

    partial void OnParallelChanged(string value)
    {
        int? jobs = int.TryParse(value, out var n) ? n : null;
        if (_paride is not null && _paride.Config.ParallelJobs != jobs)
            _paride.UpdateConfig(_paride.Config with { ParallelJobs = jobs });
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

    /// <summary>Context menu: Create parity ▸ a strategy (Auto, PerFolder, PerSubfolder, PerFile).</summary>
    [RelayCommand]
    private Task CreateWith(string mode) =>
        Selected is { CanCreate: true } n && Enum.TryParse<PlanMode>(mode, out var m) ? CreateParity(n.RelPath, m) : Task.CompletedTask;

    /// <summary>Saves a strategy as the root's default ("") or as a folder rule, replacing an earlier one.</summary>
    private void RememberStrategy(string folder, PlanOptions o)
    {
        var c = _paride!.Config;
        _paride.UpdateConfig(folder.Length == 0
            ? c with { DefaultStrategy = o.Mode, SubfolderDepth = o.Depth, LargeFilesSeparate = o.LargeFilesSeparate }
            : c with
            {
                FolderRules = c.FolderRules.Where(r => r.Path != folder)
                    .Append(new FolderRule(folder, o.Mode, o.Depth, o.LargeFilesSeparate))
                    .OrderBy(r => r.Path, StringComparer.Ordinal).ToList(),
            });
    }

    [RelayCommand]
    private async Task OpenSettings()
    {
        if (_paride is null || ShowSettings is null || IsBusy) return;
        var before = _paride.Config;
        if (await ShowSettings(new SettingsViewModel(before, RootTitle)) is not { } after) return;
        _paride.UpdateConfig(after);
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

    /// <summary>
    /// Verifies the sets under a path, as many at a time as the root allows. Progress is the average over all sets;
    /// the tree updates as each set finishes. Continuations run on the UI thread, so the counters need no locking.
    /// </summary>
    private Task Verify(string relPath) => WithEngine("Verifying", async (engine, ct) =>
    {
        var sets = VerifyService.SetsUnder(_index!, relPath);
        int total = sets.Count, done = 0, damaged = 0, parallel = _paride!.Config.EffectiveParallelJobs;
        var running = new Dictionary<ParSet, double>();
        var finished = new HashSet<ParSet>();

        void Update()
        {
            ProgressKnown = true;
            Progress = total == 0 ? 100 : (done * 100 + running.Values.Sum()) / total;
            Status = $"Verifying {total} set(s), {parallel} at a time: {done} done, {running.Count} running" +
                     (damaged > 0 ? $", {damaged} damaged" : "");
        }

        var progress = new Progress<(ParSet Set, Par2Progress Progress)>(x =>
        {
            if (finished.Contains(x.Set)) return;
            running[x.Set] = x.Progress.Phase == "Scanning" ? x.Progress.Percent : 0;
            Update();
        });

        Update();
        await new VerifyService(_paride, engine).VerifyNodeAsync(_index!, relPath, progress, ct, parallel, run =>
        {
            finished.Add(run.Set);
            running.Remove(run.Set);
            done++;
            if (run.Record.Outcome != VerifyOutcome.Ok) damaged++;
            RebuildTree();
            Update();
        });
        Status = damaged == 0 ? $"Verified {total} set(s): no damage." : $"Verified {total} set(s): {damaged} damaged.";
    });

    private Task Repair(string relPath) => WithEngine("Repairing", async (engine, ct) =>
    {
        var sets = RepairAssessor.DamagedSetsUnder(_index!, relPath, _paride!.Store.LatestVerifies());
        if (sets.Count == 0) { Status = "Nothing known to be damaged here; verify first."; return; }
        if (ShowRepair is null) return;
        Status = "Repair: checking the damaged sets…";
        var dialog = new RepairViewModel(_paride, engine, sets);
        var choice = await ShowRepair(dialog);
        if (dialog.Checked) RebuildTree();
        if (choice is null || choice.Sets.Count == 0) { Status = "Repair cancelled."; return; }
        sets = choice.Sets;

        var service = new RepairService(_paride, engine);
        int ok = 0;
        foreach (var set in sets)
        {
            var label = $"Repairing {set.Par2Files[0]}";
            Status = label;
            if ((await service.RepairSetAsync(set, ProgressFor(label), ct, choice.KeepOriginals)).Success) ok++;
        }
        await ReindexCore(ct);
        Status = ok == sets.Count ? $"Repaired {ok} set(s)." : $"Repaired {ok} of {sets.Count} set(s); see the log for the rest.";
    });

    private Task CreateParity(string relPath, PlanMode? mode = null) => WithEngine("Planning", async (engine, ct) =>
    {
        var config = _paride!.Config;
        bool Exists(string rel) => File.Exists(Path.Combine(_paride.RootPath, rel));
        var scopeFolder = _index!.Files.ContainsKey(relPath) ? RootIndexer.DirName(relPath) : relPath;
        var options = new CreatePlanner(config, Exists).OptionsFor(scopeFolder); // the folder's rule, else the default
        if (mode is { } m) options = options with { Mode = m };
        if (!_index!.Uncovered.Any(f => relPath.Length == 0 || f.RelPath == relPath || f.RelPath.StartsWith(relPath + "/", StringComparison.Ordinal)))
        {
            Status = "Every file here already has parity.";
            return;
        }
        CreatePlan? plan = new CreatePlanner(config, Exists).Plan(_index, relPath, options);
        if (ConfirmPlan is not null)
        {
            IsBusy = false; // the dialog is interactive
            var preview = new PlanViewModel(_index, relPath, config, Exists, options, Media.ToString());
            plan = await ConfirmPlan(preview);
            IsBusy = true;
            if (plan is null) { Status = "Create cancelled."; return; }
            if (preview is { Remember: true, ScopeFolder: { } folder }) RememberStrategy(folder, preview.Options);
        }

        var service = new CreateService(_paride, engine);
        if (service.SpaceLeftAfter(plan) is < 0 and var left)
        {
            Status = $"Not enough free space for this plan: {NodeViewModel.Bytes(-left)} short.";
            return;
        }
        int failed = 0;
        for (int i = 0; i < plan.Sets.Count; i++)
        {
            var label = $"Creating {i + 1} of {plan.Sets.Count}: {plan.Sets[i].Par2Path}";
            Status = label;
            if (!(await service.CreateSetAsync(plan.Sets[i], plan, ProgressFor(label), ct)).Success) failed++;
        }
        await ReindexCore(ct);
        Status = failed == 0 ? $"Created {plan.Sets.Count} set(s). Verify them to mark them intact." : $"{failed} of {plan.Sets.Count} set(s) failed.";
    });

    private Task WithEngine(string what, Func<Par2Engine, CancellationToken, Task> work)
    {
        if (_paride is null || _index is null) return Task.CompletedTask;
        var engine = Engine();
        if (engine is null)
        {
            Status = "The par2 engine was not found. Build it with tools/build-par2, or set its path in settings.json.";
            return Task.CompletedTask;
        }
        return Run(what, ct => work(engine, ct));
    }

    private IProgress<Par2Progress> ProgressFor(string label) => new Progress<Par2Progress>(p =>
    {
        ProgressKnown = true;
        Progress = p.Percent;
        Status = $"{label} · {p.Phase} {p.Percent:0}%";
    });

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
            _paride?.MarkUnhealthy();
            Status = $"{what} failed: {e.Message}";
        }
        finally
        {
            IsBusy = false;
            ProgressKnown = false;
            _cts.Dispose();
            _cts = null;
        }
    }

    /// <summary>Closes the root; a healthy catalog is backed up.</summary>
    public void Close()
    {
        _cts?.Cancel();
        _paride?.Dispose();
        _paride = null;
        _index = null;
        Nodes.Clear();
        Selected = null;
        OnPropertyChanged(nameof(HasRoot));
        OnPropertyChanged(nameof(CanAct));
    }
}

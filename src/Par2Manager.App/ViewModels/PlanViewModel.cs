using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using Par2Manager.Core.Catalog;
using Par2Manager.Core.Indexing;
using Par2Manager.Core.Planning;

namespace Par2Manager.App.ViewModels;

/// <summary>A strategy as the Settings combo box shows it.</summary>
public sealed record StrategyChoice(PlanMode Mode, string Label)
{
    public override string ToString() => Label;

    public static IReadOnlyList<StrategyChoice> All { get; } =
    [
        new(PlanMode.PerFolder, "Per folder"),
        new(PlanMode.PerFile, "Per file"),
    ];

    public static StrategyChoice For(PlanMode mode) => All.First(c => c.Mode == mode);
}

/// <summary>
/// The create dialog (doc/ui.md, Create parity): per folder or per file, each with its exceptions as tickboxes and
/// editable limits, the redundancy, and one row per planned set. Every change plans again at once.
/// </summary>
public sealed partial class PlanViewModel : ObservableObject
{
    private const decimal MB = 1024 * 1024, GB = 1024 * MB;

    private readonly RootIndex _index;
    private readonly string _scope;
    private readonly RootConfig _config;
    private readonly Func<string, bool> _exists;

    [ObservableProperty] private CreatePlan _plan;
    [ObservableProperty] private string _totals = "";
    [ObservableProperty] private string _createLabel = "";
    [ObservableProperty] private bool _hasSets;

    [ObservableProperty, NotifyPropertyChangedFor(nameof(IsPerFile), nameof(Options))] private bool _isPerFolder;
    [ObservableProperty, NotifyPropertyChangedFor(nameof(Options), nameof(PerFolderExample), nameof(PerFileExample))] private bool _exceptLargeFiles;
    [ObservableProperty, NotifyPropertyChangedFor(nameof(Config))] private decimal _largeFileGB;
    [ObservableProperty, NotifyPropertyChangedFor(nameof(Options), nameof(PerFolderExample), nameof(PerFileExample))] private bool _exceptLargeFolders;
    [ObservableProperty, NotifyPropertyChangedFor(nameof(Config))] private decimal _largeFolderGB;
    [ObservableProperty, NotifyPropertyChangedFor(nameof(Options), nameof(PerFolderExample), nameof(PerFileExample))] private bool _smallFoldersTogether;
    [ObservableProperty, NotifyPropertyChangedFor(nameof(Config))] private decimal _smallFolderMB;
    [ObservableProperty, NotifyPropertyChangedFor(nameof(Config))] private decimal _redundancy;

    public ObservableCollection<PlanRowViewModel> Rows { get; } = [];

    /// <summary>The plan as a file tree with a bracket per set.</summary>
    public ObservableCollection<PlanTreeRow> TreeRows { get; } = [];

    /// <summary>Folders switched away from their default state (many files: collapsed; otherwise expanded).</summary>
    private readonly HashSet<string> _toggled = new(StringComparer.Ordinal);

    /// <summary>Tree (default) or the flat list of sets.</summary>
    [ObservableProperty, NotifyPropertyChangedFor(nameof(ShowList))] private bool _showTree = true;

    public bool ShowList
    {
        get => !ShowTree;
        set => ShowTree = !value;
    }

    /// <summary>For the ⓘ examples: each strategy with the tickboxes as they are now.</summary>
    public PlanOptions PerFolderExample => Options with { Mode = PlanMode.PerFolder };
    public PlanOptions PerFileExample => Options with { Mode = PlanMode.PerFile };
    public string ScopeText { get; }
    public string Footnote { get; }

    public bool IsPerFile
    {
        get => !IsPerFolder;
        set => IsPerFolder = !value;
    }

    /// <summary>For the diagram and the planner.</summary>
    public PlanOptions Options => new()
    {
        Mode = IsPerFolder ? PlanMode.PerFolder : PlanMode.PerFile,
        ExceptLargeFiles = ExceptLargeFiles,
        ExceptLargeFolders = ExceptLargeFolders,
        SmallFoldersTogether = SmallFoldersTogether,
    };

    /// <summary>The root's settings with the limits and redundancy of this dialog.</summary>
    public RootConfig Config => _config with
    {
        RedundancyPercent = (double)Redundancy,
        LargeFileBytes = (long)(LargeFileGB * GB),
        LargeFolderBytes = (long)(LargeFolderGB * GB),
        SmallFolderBytes = (long)(SmallFolderMB * MB),
    };

    public PlanViewModel(RootIndex index, string scope, RootConfig config, Func<string, bool> exists, PlanOptions options, string medium)
    {
        _index = index;
        _scope = scope;
        _config = config;
        _exists = exists;
        _isPerFolder = options.Mode == PlanMode.PerFolder;
        _exceptLargeFiles = options.ExceptLargeFiles;
        _exceptLargeFolders = options.ExceptLargeFolders;
        _smallFoldersTogether = options.SmallFoldersTogether;
        _largeFileGB = Math.Round(config.LargeFileBytes / GB, 1);
        _largeFolderGB = Math.Round(config.LargeFolderBytes / GB, 1);
        _smallFolderMB = Math.Round(config.SmallFolderBytes / MB);
        _redundancy = (decimal)config.RedundancyPercent;
        _plan = new CreatePlanner(Config, exists).Plan(index, scope, Options);
        ScopeText = scope.Length == 0 ? "Everything without parity on this root." : $"Files without parity in {scope}.";
        Footnote = $"Per-file sets use up to {config.SourceBlocksPerFile:N0} blocks; " +
                   $"{config.RecoveryFileCount} recovery file{(config.RecoveryFileCount == 1 ? "" : "s")} per set. " +
                   $"Existing sets are left as they are. Medium: {medium}, one create at a time.";
        Refresh();
    }

    private void Replan() => Plan = new CreatePlanner(Config, _exists).Plan(_index, _scope, Options);

    private void RebuildTree() => PlanTreeBuilder.Build(TreeRows, Plan, Options, Config, _toggled, ToggleFolder);

    /// <summary>The theme changed: the tree's set colours are picked again.</summary>
    public void Recolour() => RebuildTree();

    private void ToggleFolder(string folder)
    {
        if (!_toggled.Remove(folder)) _toggled.Add(folder);
        RebuildTree();
    }

    partial void OnIsPerFolderChanged(bool value) => Replan();
    partial void OnExceptLargeFilesChanged(bool value) => Replan();
    partial void OnLargeFileGBChanged(decimal value) => Replan();
    partial void OnExceptLargeFoldersChanged(bool value) => Replan();
    partial void OnLargeFolderGBChanged(decimal value) => Replan();
    partial void OnSmallFoldersTogetherChanged(bool value) => Replan();
    partial void OnSmallFolderMBChanged(decimal value) => Replan();
    partial void OnRedundancyChanged(decimal value) => Replan();
    partial void OnPlanChanged(CreatePlan value) => Refresh();

    private void Refresh()
    {
        Rows.Clear();
        foreach (var s in Plan.Sets) Rows.Add(new PlanRowViewModel(s));
        RebuildTree();
        HasSets = Plan.Sets.Count > 0;
        Totals = $"{Plan.Sets.Count:N0} sets · {Plan.FileCount:N0} files · {NodeViewModel.Bytes(Plan.DataBytes)} data · " +
                 $"{NodeViewModel.Bytes(Plan.ParityBytes)} parity ({Plan.RedundancyPercent:0.##}%)";
        CreateLabel = $"Create {Plan.Sets.Count:N0} set{(Plan.Sets.Count == 1 ? "" : "s")}";
    }
}

public sealed class PlanRowViewModel(PlannedSet set)
{
    public PlannedSet Set { get; } = set;
    public string Par2Path => Set.Par2Path;
    public string Strategy => Set.Strategy == PlannedStrategy.PerFile ? "File" : "Folder";
    public string Files => Set.Files.Count.ToString("N0");
    public string Data => NodeViewModel.Bytes(Set.DataBytes);
    public string Block => NodeViewModel.Bytes(Set.BlockSize);
    public string BlockTip => $"{Set.SourceBlocks:N0} blocks of {NodeViewModel.Bytes(Set.BlockSize)}, {Set.RecoveryBlocks:N0} recovery blocks";
    public string Parity => NodeViewModel.Bytes(Set.ParityBytes);
}

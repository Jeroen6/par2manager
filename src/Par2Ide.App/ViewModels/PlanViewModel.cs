using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Par2Ide.Core.Catalog;
using Par2Ide.Core.Indexing;
using Par2Ide.Core.Planning;

namespace Par2Ide.App.ViewModels;

/// <summary>A strategy as the combo boxes show it.</summary>
public sealed record StrategyChoice(PlanMode Mode, string Label, string Hint)
{
    public override string ToString() => Label;

    public static IReadOnlyList<StrategyChoice> All { get; } =
    [
        new(PlanMode.Auto, "Auto: merge folders up to the cap",
            "Small files are merged into as few folder sets as the cap allows; subfolders join their parent when they fit."),
        new(PlanMode.PerFolder, "Per folder",
            "One set per folder with all its own files, however large; every subfolder gets its own set."),
        new(PlanMode.PerSubfolder, "Per subfolder",
            "One set per subfolder at the chosen depth with everything below it, however large; loose files get a set per folder."),
        new(PlanMode.PerFile, "Per file",
            "Every file its own set."),
    ];

    public static StrategyChoice For(PlanMode mode) => All.First(c => c.Mode == mode);
}

/// <summary>
/// The create preview (doc/ui.md, Create parity): strategy and redundancy at the top, one row per planned set.
/// Changing a setting plans again at once; a row can be regrouped on its own.
/// </summary>
public sealed partial class PlanViewModel : ObservableObject
{
    private readonly RootIndex _index;
    private readonly string _scope;
    private readonly RootConfig _config;
    private readonly Func<string, bool> _exists;
    private CreatePlanner _planner;

    [ObservableProperty] private CreatePlan _plan;
    [ObservableProperty] private string _totals = "";
    [ObservableProperty] private string _createLabel = "";
    [ObservableProperty] private bool _hasSets;

    [ObservableProperty, NotifyPropertyChangedFor(nameof(IsPerSubfolder), nameof(StrategyHint), nameof(CanSplitLarge), nameof(Options))]
    private StrategyChoice _strategy;

    [ObservableProperty, NotifyPropertyChangedFor(nameof(Options))] private decimal _depth;
    [ObservableProperty, NotifyPropertyChangedFor(nameof(Options))] private bool _largeFilesSeparate;
    [ObservableProperty, NotifyPropertyChangedFor(nameof(Config))] private decimal _redundancy;
    [ObservableProperty, NotifyPropertyChangedFor(nameof(Options))] private bool _followRules = true;

    /// <summary>Save the strategy as a folder rule (or, for the whole root, as its default).</summary>
    [ObservableProperty] private bool _remember;

    public ObservableCollection<PlanRowViewModel> Rows { get; } = [];
    public IReadOnlyList<StrategyChoice> Strategies => StrategyChoice.All;
    public bool IsPerSubfolder => Strategy.Mode == PlanMode.PerSubfolder;
    /// <summary>The large-file split and the cap belong to Auto; the other strategies keep folders together.</summary>
    public bool CanSplitLarge => Strategy.Mode == PlanMode.Auto;
    public string StrategyHint => Strategy.Hint;
    public string ScopeText { get; }
    public string LargeLabel { get; }
    public string Footnote { get; }

    /// <summary>The scope's folder ("" = root); null when a single file was chosen (nothing to remember).</summary>
    public string? ScopeFolder { get; }
    public bool CanRemember => ScopeFolder is not null;
    public string RememberLabel => ScopeFolder is "" ? "Make this the default strategy for this root"
        : $"Remember this strategy for {ScopeFolder}";

    public bool HasRules { get; }
    public string RulesText { get; }

    /// <summary>For the diagram.</summary>
    public PlanOptions Options => new()
    {
        Mode = Strategy.Mode,
        Depth = (int)Depth,
        LargeFilesSeparate = LargeFilesSeparate,
        FollowFolderRules = FollowRules,
    };

    public RootConfig Config => _config with { RedundancyPercent = (double)Redundancy };

    public PlanViewModel(RootIndex index, string scope, RootConfig config, Func<string, bool> exists, PlanOptions options, string medium)
    {
        _index = index;
        _scope = scope;
        _config = config;
        _exists = exists;
        _strategy = StrategyChoice.For(options.Mode);
        _depth = options.Depth;
        _largeFilesSeparate = options.LargeFilesSeparate;
        _redundancy = (decimal)config.RedundancyPercent;
        _planner = Planner();
        _plan = _planner.Plan(index, scope, Options);
        ScopeText = scope.Length == 0 ? "Everything without parity on this root." : $"Files without parity in {scope}.";
        ScopeFolder = index.Files.ContainsKey(scope) ? null : scope;
        _remember = ScopeFolder is { Length: > 0 } f && _planner.RuleAt(f) is not null;
        var rules = ScopeFolder is null ? [] : _planner.RulesBelow(ScopeFolder);
        HasRules = rules.Count > 0;
        RulesText = "Follow the strategies remembered for " + string.Join("; ", rules.Select(r =>
            $"{r.Path} ({StrategyChoice.For(r.Mode).Label.Split(':')[0].ToLowerInvariant()}" +
            $"{(r.Mode == PlanMode.PerSubfolder ? $", depth {r.Depth}" : "")})"));
        LargeLabel = $"Files of {NodeViewModel.Bytes(config.PerFileThresholdBytes)} or more get a set of their own";
        Footnote = $"Sets hold at most {NodeViewModel.Bytes(config.FolderSetMaxBytes)} or {config.FolderSetMaxFiles:N0} files; " +
                   $"per-file sets use up to {config.SourceBlocksPerFile:N0} blocks; " +
                   $"{config.RecoveryFileCount} recovery file{(config.RecoveryFileCount == 1 ? "" : "s")} per set. " +
                   $"Existing sets are left as they are. Medium: {medium}, one create at a time.";
        Refresh();
    }

    private CreatePlanner Planner() => new(Config, _exists);

    private void Replan()
    {
        _planner = Planner();
        Plan = _planner.Plan(_index, _scope, Options);
    }

    partial void OnStrategyChanged(StrategyChoice value) => Replan();
    partial void OnDepthChanged(decimal value) => Replan();
    partial void OnLargeFilesSeparateChanged(bool value) => Replan();
    partial void OnRedundancyChanged(decimal value) => Replan();
    partial void OnFollowRulesChanged(bool value) => Replan();
    partial void OnPlanChanged(CreatePlan value) => Refresh();

    private void Refresh()
    {
        Rows.Clear();
        foreach (var s in Plan.Sets) Rows.Add(new PlanRowViewModel(s, Regroup));
        HasSets = Plan.Sets.Count > 0;
        Totals = $"{Plan.Sets.Count:N0} sets · {Plan.FileCount:N0} files · {NodeViewModel.Bytes(Plan.DataBytes)} data · " +
                 $"{NodeViewModel.Bytes(Plan.ParityBytes)} parity ({Plan.RedundancyPercent:0.##}%)";
        CreateLabel = $"Create {Plan.Sets.Count:N0} set{(Plan.Sets.Count == 1 ? "" : "s")}";
    }

    private void Regroup(PlanRowViewModel row, PlanMode mode) => Plan = _planner.Regroup(Plan, [row.Set], mode);
}

public sealed partial class PlanRowViewModel(PlannedSet set, Action<PlanRowViewModel, PlanMode> regroup) : ObservableObject
{
    public PlannedSet Set { get; } = set;
    public string Par2Path => Set.Par2Path;

    public string Strategy => Set.Strategy == PlannedStrategy.PerFile ? "File"
        : Set.Files.Any(f => Core.Indexing.RootIndexer.DirName(f.RelPath) != Set.BaseFolder) ? "Folders" : "Folder";

    public string Files => Set.Files.Count.ToString("N0");
    public string Block => NodeViewModel.Bytes(Set.BlockSize);
    public string BlockTip => $"{Set.SourceBlocks:N0} blocks of {NodeViewModel.Bytes(Set.BlockSize)}, {Set.RecoveryBlocks:N0} recovery blocks";
    public string Data => NodeViewModel.Bytes(Set.DataBytes);
    public string Parity => NodeViewModel.Bytes(Set.ParityBytes);
    public bool Changed => Set.Regrouped;

    /// <summary>Only offered where it changes something.</summary>
    public bool CanSplitPerFile => Set.Files.Count > 1;
    public bool CanSplitPerFolder => Set.Files.Select(f => Core.Indexing.RootIndexer.DirName(f.RelPath)).Distinct().Count() > 1;

    [RelayCommand] private void PerFile() => regroup(this, PlanMode.PerFile);
    [RelayCommand] private void PerFolder() => regroup(this, PlanMode.PerFolder);
    [RelayCommand] private void PerSubfolder() => regroup(this, PlanMode.PerSubfolder);
}

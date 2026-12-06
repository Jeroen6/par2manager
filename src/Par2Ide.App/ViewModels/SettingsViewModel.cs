using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Par2Ide.Core.Catalog;
using Par2Ide.Core.Planning;

namespace Par2Ide.App.ViewModels;

/// <summary>
/// Settings of one root, kept in its <c>.paride/root.json</c> so they travel with the disk (doc/ui.md, Settings).
/// </summary>
public sealed partial class SettingsViewModel : ObservableObject
{
    private const decimal MB = 1024 * 1024, GB = 1024 * MB;
    private readonly RootConfig _original;

    public SettingsViewModel(RootConfig config, string rootTitle)
    {
        _original = config;
        RootTitle = rootTitle;
        _redundancy = (decimal)config.RedundancyPercent;
        _blocks = config.SourceBlocksPerFile;
        foreach (var r in config.FolderRules) Rules.Add(new FolderRuleViewModel(r, Rules.Remove));
        _recoveryFiles = config.RecoveryFileCount;
        _uniform = config.UniformRecoveryFiles;
        _strategy = StrategyChoice.For(config.DefaultStrategy);
        _depth = config.SubfolderDepth;
        _largeFilesSeparate = config.LargeFilesSeparate;
        _largeFileMB = Math.Round(config.PerFileThresholdBytes / MB);
        _capGB = Math.Round(config.FolderSetMaxBytes / GB, 1);
        _capFiles = config.FolderSetMaxFiles;
        _verifyDays = config.VerifyIntervalDays;
        _media = config.Media;
        _parallel = config.ParallelJobs?.ToString() ?? "Auto";
        _excluded = string.Join(Environment.NewLine, config.ExcludedNames);
    }

    public string RootTitle { get; }

    // Protection
    [ObservableProperty, NotifyPropertyChangedFor(nameof(RedundancyHint), nameof(Config))] private decimal _redundancy;
    [ObservableProperty, NotifyPropertyChangedFor(nameof(RedundancyHint), nameof(Config))] private decimal _blocks;
    [ObservableProperty, NotifyPropertyChangedFor(nameof(SeveralFiles), nameof(FilesHint))] private decimal _recoveryFiles;
    [ObservableProperty, NotifyPropertyChangedFor(nameof(FilesHint))] private bool _uniform;

    public bool SeveralFiles => RecoveryFiles > 1;

    /// <summary>What the settings mean for a 10 GB file, computed by the planner.</summary>
    public string RedundancyHint
    {
        get
        {
            var set = new CreatePlanner(Config).Plan(new Core.Indexing.RootIndex
            {
                RootPath = "",
                Files = new Dictionary<string, Core.Indexing.FsFile> { ["movie.mkv"] = new("movie.mkv", 10L << 30, DateTime.UnixEpoch) },
                Sets = [],
                Coverage = new Dictionary<string, IReadOnlyList<Core.Indexing.ParSet>>(),
                UnreadablePar2Files = [],
                Excluded = new HashSet<string>(),
            }, "", PlanMode.PerFile).Sets[0];
            return $"A 10 GB file: {set.SourceBlocks:N0} blocks of {NodeViewModel.Bytes(set.BlockSize)}, " +
                   $"{set.RecoveryBlocks:N0} recovery blocks = {NodeViewModel.Bytes(set.ParityBytes)} of parity " +
                   $"(incl. {NodeViewModel.Bytes(set.ChecksumBytes)} of checksums per par2 file). " +
                   $"Repairs up to {set.RecoveryBlocks:N0} damaged blocks; one flipped bit costs one block. " +
                   "Bitrot hits a few blocks at a time, so small blocks and a fraction of a percent go far.";
        }
    }

    public RootConfig Config => _original with
    {
        RedundancyPercent = (double)Redundancy,
        SourceBlocksPerFile = (int)Blocks,
        FolderSetMaxBytes = (long)(CapGB * GB),
        PerFileThresholdBytes = (long)(LargeFileMB * MB),
        FolderRules = [],
    };

    /// <summary>For the diagram.</summary>
    public PlanOptions Options => new() { Mode = Strategy.Mode, Depth = (int)Depth, LargeFilesSeparate = LargeFilesSeparate };

    public ObservableCollection<FolderRuleViewModel> Rules { get; } = [];

    public string FilesHint => RecoveryFiles <= 1
        ? "Each set: one small index file (name.par2) and one recovery file (name.vol00+NN.par2). Fewest files on disk."
        : Uniform
            ? $"Each set: the index file and {RecoveryFiles:0} recovery files of equal size."
            : $"Each set: the index file and {RecoveryFiles:0} recovery files of doubling size (par2's default), so a small repair needs only a small file.";

    // Sets
    [ObservableProperty, NotifyPropertyChangedFor(nameof(IsPerSubfolder), nameof(IsAuto), nameof(Options))] private StrategyChoice _strategy;
    [ObservableProperty, NotifyPropertyChangedFor(nameof(Options))] private decimal _depth;
    [ObservableProperty, NotifyPropertyChangedFor(nameof(Options))] private bool _largeFilesSeparate;
    [ObservableProperty, NotifyPropertyChangedFor(nameof(Config))] private decimal _largeFileMB;
    [ObservableProperty, NotifyPropertyChangedFor(nameof(Config))] private decimal _capGB;
    [ObservableProperty] private decimal _capFiles;

    public IReadOnlyList<StrategyChoice> Strategies => StrategyChoice.All;
    public bool IsPerSubfolder => Strategy.Mode == PlanMode.PerSubfolder;
    public bool IsAuto => Strategy.Mode == PlanMode.Auto;

    // Verification
    [ObservableProperty] private decimal _verifyDays;
    [ObservableProperty] private StorageMedia _media;
    [ObservableProperty] private string _parallel;

    public IReadOnlyList<StorageMedia> MediaChoices { get; } = Enum.GetValues<StorageMedia>();
    public IReadOnlyList<string> ParallelChoices { get; } = ["Auto", "1", "2", "3", "4", "6", "8"];

    // Excluded
    [ObservableProperty] private string _excluded;

    public RootConfig Result() => _original with
    {
        RedundancyPercent = (double)Redundancy,
        SourceBlocksPerFile = (int)Blocks,
        FolderRules = Rules.Select(r => r.Rule).ToList(),
        RecoveryFileCount = (int)RecoveryFiles,
        UniformRecoveryFiles = Uniform,
        DefaultStrategy = Strategy.Mode,
        SubfolderDepth = (int)Depth,
        LargeFilesSeparate = LargeFilesSeparate,
        PerFileThresholdBytes = (long)(LargeFileMB * MB),
        FolderSetMaxBytes = (long)(CapGB * GB),
        FolderSetMaxFiles = (int)CapFiles,
        VerifyIntervalDays = (int)VerifyDays,
        Media = Media,
        ParallelJobs = int.TryParse(Parallel, out var n) ? n : null,
        ExcludedNames = Excluded.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Distinct(StringComparer.OrdinalIgnoreCase).ToList(),
    };
}

public sealed partial class FolderRuleViewModel(FolderRule rule, Func<FolderRuleViewModel, bool> remove)
{
    public FolderRule Rule { get; } = rule;
    public string Path => Rule.Path;

    public string Text => StrategyChoice.For(Rule.Mode).Label.Split(':')[0] +
                          (Rule.Mode == PlanMode.PerSubfolder ? $", depth {Rule.Depth}" : "") +
                          (Rule.Mode != PlanMode.Auto ? "" : Rule.LargeFilesSeparate ? ", large files alone" : ", large files included");

    [RelayCommand]
    private void Remove() => remove(this);
}

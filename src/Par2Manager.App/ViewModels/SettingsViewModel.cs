using CommunityToolkit.Mvvm.ComponentModel;
using Par2Manager.Core.Catalog;
using Par2Manager.Core.Planning;

namespace Par2Manager.App.ViewModels;

/// <summary>
/// Settings of one root, kept in its <c>.par2manager/root.json</c> so they travel with the disk (doc/ui.md, Settings).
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
        _recoveryFiles = config.RecoveryFileCount;
        _uniform = config.UniformRecoveryFiles;
        _strategy = StrategyChoice.For(config.CreateStrategy);
        _exceptLargeFiles = config.ExceptLargeFiles;
        _largeFileGB = Math.Round(config.LargeFileBytes / GB, 1);
        _exceptLargeFolders = config.ExceptLargeFolders;
        _largeFolderGB = Math.Round(config.LargeFolderBytes / GB, 1);
        _smallFoldersTogether = config.SmallFoldersTogether;
        _smallFolderMB = Math.Round(config.SmallFolderBytes / MB);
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
        LargeFileBytes = (long)(LargeFileGB * GB),
        LargeFolderBytes = (long)(LargeFolderGB * GB),
        SmallFolderBytes = (long)(SmallFolderMB * MB),
    };

    /// <summary>For the diagram.</summary>
    public PlanOptions Options => new()
    {
        Mode = Strategy.Mode,
        ExceptLargeFiles = ExceptLargeFiles,
        ExceptLargeFolders = ExceptLargeFolders,
        SmallFoldersTogether = SmallFoldersTogether,
    };

    public string FilesHint => RecoveryFiles <= 1
        ? "Each set: one small index file (name.par2) and one recovery file (name.vol00+NN.par2). Fewest files on disk."
        : Uniform
            ? $"Each set: the index file and {RecoveryFiles:0} recovery files of equal size."
            : $"Each set: the index file and {RecoveryFiles:0} recovery files of doubling size (par2's default), so a small repair needs only a small file.";

    // Sets
    [ObservableProperty, NotifyPropertyChangedFor(nameof(Options))] private StrategyChoice _strategy;
    [ObservableProperty, NotifyPropertyChangedFor(nameof(Options))] private bool _exceptLargeFiles;
    [ObservableProperty, NotifyPropertyChangedFor(nameof(Config))] private decimal _largeFileGB;
    [ObservableProperty, NotifyPropertyChangedFor(nameof(Options))] private bool _exceptLargeFolders;
    [ObservableProperty, NotifyPropertyChangedFor(nameof(Config))] private decimal _largeFolderGB;
    [ObservableProperty, NotifyPropertyChangedFor(nameof(Options))] private bool _smallFoldersTogether;
    [ObservableProperty, NotifyPropertyChangedFor(nameof(Config))] private decimal _smallFolderMB;

    public IReadOnlyList<StrategyChoice> Strategies => StrategyChoice.All;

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
        RecoveryFileCount = (int)RecoveryFiles,
        UniformRecoveryFiles = Uniform,
        CreateStrategy = Strategy.Mode,
        ExceptLargeFiles = ExceptLargeFiles,
        LargeFileBytes = (long)(LargeFileGB * GB),
        ExceptLargeFolders = ExceptLargeFolders,
        LargeFolderBytes = (long)(LargeFolderGB * GB),
        SmallFoldersTogether = SmallFoldersTogether,
        SmallFolderBytes = (long)(SmallFolderMB * MB),
        VerifyIntervalDays = (int)VerifyDays,
        Media = Media,
        ParallelJobs = int.TryParse(Parallel, out var n) ? n : null,
        ExcludedNames = Excluded.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Distinct(StringComparer.OrdinalIgnoreCase).ToList(),
    };
}

using Par2Manager.Core.Catalog;
using Par2Manager.Core.Indexing;

namespace Par2Manager.Core.Planning;

public enum PlanMode
{
    /// <summary>One set per folder with its own files (subfolders get their own sets).</summary>
    PerFolder,
    /// <summary>One set per file.</summary>
    PerFile,
}

/// <summary>The create dialog's choice: a strategy and its exceptions (doc/spec.md, Strategies).</summary>
public sealed record PlanOptions
{
    public PlanMode Mode { get; init; } = PlanMode.PerFolder;

    /// <summary>Per folder: files of <see cref="RootConfig.LargeFileBytes"/> or more get a set of their own.</summary>
    public bool ExceptLargeFiles { get; init; } = true;

    /// <summary>Per folder: a folder whose own files add up to <see cref="RootConfig.LargeFolderBytes"/> or more gets
    /// a set per file.</summary>
    public bool ExceptLargeFolders { get; init; } = true;

    /// <summary>Per file: a folder whose own files add up to less than <see cref="RootConfig.SmallFolderBytes"/> gets
    /// one set.</summary>
    public bool SmallFoldersTogether { get; init; } = true;

    public static PlanOptions From(RootConfig config) => new()
    {
        Mode = config.CreateStrategy,
        ExceptLargeFiles = config.ExceptLargeFiles,
        ExceptLargeFolders = config.ExceptLargeFolders,
        SmallFoldersTogether = config.SmallFoldersTogether,
    };
}

public enum PlannedStrategy
{
    PerFile,
    PerFolder,
}

public sealed record PlannedSet
{
    public required PlannedStrategy Strategy { get; init; }

    /// <summary>Folder the stored names are relative to.</summary>
    public required string BaseFolder { get; init; }

    public required string Par2Path { get; init; }
    /// <summary>The files to protect, with the size seen at planning time.</summary>
    public required IReadOnlyList<FsFile> Files { get; init; }
    public required long DataBytes { get; init; }
    public required long BlockSize { get; init; }
    public required int SourceBlocks { get; init; }
    public required int RecoveryBlocks { get; init; }
    public required int MemoryMB { get; init; }

    /// <summary>
    /// The engine reads the data once. Otherwise (memory budget too small, or blocks over 32 MB) it reads every file
    /// in full to hash it first, then again to compute recovery data.
    /// </summary>
    public bool SinglePass { get; init; } = true;

    /// <summary>Recovery files (-n) for this set: the setting, but never more than its recovery blocks.</summary>
    public int RecoveryFiles { get; init; } = 1;

    /// <summary>Recovery data plus the checksum table (20 bytes per source block) that the index file and every
    /// recovery file carry.</summary>
    public long ParityBytes => RecoveryBlocks * BlockSize + ChecksumBytes * (RecoveryFiles + 1);

    public long ChecksumBytes => SourceBlocks * 20L;
}

public sealed record CreatePlan(IReadOnlyList<PlannedSet> Sets, double RedundancyPercent)
{
    /// <summary>Recovery files per set (-n); fewer when a set has fewer recovery blocks.</summary>
    public int RecoveryFileCount { get; init; } = 1;

    /// <summary>Recovery files of equal size (-u) rather than doubling sizes.</summary>
    public bool UniformRecoveryFiles { get; init; } = true;

    public long DataBytes => Sets.Sum(s => s.DataBytes);
    public long ParityBytes => Sets.Sum(s => s.ParityBytes);
    public int FileCount => Sets.Sum(s => s.Files.Count);
}

/// <summary>
/// Plans which par2 sets to create for the files without parity (doc/spec.md, Creating parity). Two strategies,
/// each with exceptions the user ticks: per folder (except large files, except large folders) and per file (except
/// small folders). A set is never larger than PAR2 allows: a folder with more files than source blocks is split
/// into parts. Block size is never below 4 KB, one disk sector.
/// </summary>
public sealed class CreatePlanner(RootConfig config, Func<string, bool>? fileExists = null)
{
    /// <summary>PAR2 allows 32,768 source blocks; keep a margin for per-file rounding.</summary>
    public const int MaxSourceBlocks = 32_000;

    /// <summary>PAR2's source block limit; a per-file set may use all of it.</summary>
    public const int Par2MaxSourceBlocks = 32_768;

    /// <summary>One disk sector: no block is smaller.</summary>
    public const long MinBlockSize = 4096;

    /// <summary>Memory available to one create job, in MB.</summary>
    public int MemoryBudgetMB { get; init; } = DefaultMemoryBudgetMB();

    public DateTime Today { get; init; } = DateTime.Now.Date;

    public RootConfig Config => config;

    private readonly Func<string, bool> _exists = fileExists ?? (_ => false);

    /// <summary>Name of a set at the root: the root folder's own name ("root" when it has none, e.g. a drive).</summary>
    private string _rootName = "root";

    /// <param name="scope">Folder or file to plan for ("" = whole root).</param>
    public CreatePlan Plan(RootIndex index, string scope = "", PlanMode mode = PlanMode.PerFolder) =>
        Plan(index, scope, new PlanOptions { Mode = mode });

    public CreatePlan Plan(RootIndex index, string scope, PlanOptions options)
    {
        _rootName = RootName(index);
        var files = index.Uncovered
            .Where(f => scope.Length == 0 || f.RelPath == scope || f.RelPath.StartsWith(scope + "/", StringComparison.Ordinal))
            .OrderBy(f => f.RelPath, StringComparer.Ordinal)
            .ToList();
        var taken = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var sets = new List<PlannedSet>();

        foreach (var folder in files.GroupBy(f => RootIndexer.DirName(f.RelPath)))
        {
            var own = folder.ToList();
            long bytes = own.Sum(f => f.Size);
            if (options.Mode == PlanMode.PerFile)
            {
                if (options.SmallFoldersTogether && own.Count > 1 && bytes < config.SmallFolderBytes)
                    sets.AddRange(FolderSets(folder.Key, own, taken));
                else
                    sets.AddRange(own.Select(f => PerFile(f, taken)));
                continue;
            }

            if (options.ExceptLargeFolders && bytes >= config.LargeFolderBytes)
            {
                sets.AddRange(own.Select(f => PerFile(f, taken)));
                continue;
            }
            var large = options.ExceptLargeFiles ? own.Where(f => f.Size >= config.LargeFileBytes).ToList() : [];
            sets.AddRange(large.Select(f => PerFile(f, taken)));
            var rest = own.Except(large).ToList();
            if (rest.Count > 0) sets.AddRange(FolderSets(folder.Key, rest, taken));
        }

        return new CreatePlan(sets.OrderBy(s => s.Par2Path, StringComparer.Ordinal).ToList(), config.RedundancyPercent)
        {
            RecoveryFileCount = config.RecoveryFileCount,
            UniformRecoveryFiles = config.UniformRecoveryFiles,
        };
    }

    /// <summary>
    /// One set for a folder's files, named after the folder (also for a single file); split into numbered parts only
    /// when the folder holds more files than PAR2's block limit allows.
    /// </summary>
    private IEnumerable<PlannedSet> FolderSets(string folder, List<FsFile> files, HashSet<string> taken)
    {
        var chunks = files.Chunk(MaxSourceBlocks).ToList();
        for (int i = 0; i < chunks.Count; i++)
        {
            var g = new Group(folder) { Bytes = chunks[i].Sum(f => f.Size), Part = chunks.Count > 1 ? i + 1 : 0 };
            g.Files.AddRange(chunks[i]);
            yield return PerFolder(g, taken);
        }
    }

    private static string RootName(RootIndex index)
    {
        var name = Path.GetFileName(Path.TrimEndingDirectorySeparator(index.RootPath));
        return string.IsNullOrEmpty(name) || name.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0 ? "root" : name;
    }

    private PlannedSet PerFile(FsFile f, HashSet<string> taken)
    {
        int target = Math.Clamp(config.SourceBlocksPerFile, 1, Par2MaxSourceBlocks);
        long blockSize = Math.Max(MinBlockSize, RoundUp4(Ceil(f.Size, target)));
        int source = (int)Math.Max(1, Ceil(f.Size, blockSize));
        return Make(PlannedStrategy.PerFile, RootIndexer.DirName(f.RelPath), f.RelPath + ".par2", [f], blockSize, source, taken);
    }

    private PlannedSet PerFolder(Group g, HashSet<string> taken)
    {
        g.Files.Sort((a, b) => string.CompareOrdinal(a.RelPath, b.RelPath));
        string baseFolder = g.Path;
        string name = baseFolder.Length == 0 ? _rootName : RootIndexer.FileName(baseFolder);
        if (g.Part > 0) name += $".part{g.Part}";
        string par2 = (baseFolder.Length == 0 ? "" : baseFolder + "/") + name + ".par2";

        // The smallest block size (a multiple of 4, at least 4 KB) that keeps the set within PAR2's block limit:
        // as many blocks as allowed. Every file rounds up to whole blocks, so search between the two bounds.
        long Blocks(long bs) => g.Files.Sum(f => Math.Max(1, Ceil(f.Size, bs)));
        long lo = Math.Max(MinBlockSize, RoundUp4(Ceil(g.Bytes, Par2MaxSourceBlocks)));
        long hi = Math.Max(lo, RoundUp4(Ceil(g.Bytes, Math.Max(1, Par2MaxSourceBlocks - g.Files.Count))));
        while (lo < hi)
        {
            long mid = RoundUp4(lo + (hi - lo) / 2);
            if (mid >= hi) mid = hi - 4;
            if (mid < lo || Blocks(mid) > Par2MaxSourceBlocks) lo = mid + 4; else hi = mid;
        }
        long blockSize = lo;
        return Make(PlannedStrategy.PerFolder, baseFolder, par2, g.Files, blockSize, (int)Blocks(blockSize), taken);
    }

    private PlannedSet Make(PlannedStrategy strategy, string baseFolder, string par2, IReadOnlyList<FsFile> files,
        long blockSize, int sourceBlocks, HashSet<string> taken)
    {
        par2 = FreePar2Name(par2, taken);
        taken.Add(par2);
        // Rounded to 6 digits first, so 0.25% of 400 blocks is exactly 1, not 2 after floating-point error.
        int recovery = (int)Math.Max(1, Math.Ceiling(Math.Round(sourceBlocks * config.RedundancyPercent / 100.0, 6)));
        long recoveryMB = Ceil(recovery * blockSize, 1024 * 1024);
        return new PlannedSet
        {
            Strategy = strategy,
            BaseFolder = baseFolder,
            Par2Path = par2,
            Files = files.ToList(),
            DataBytes = files.Sum(f => f.Size),
            BlockSize = blockSize,
            SourceBlocks = sourceBlocks,
            RecoveryBlocks = recovery,
            RecoveryFiles = Math.Clamp(config.RecoveryFileCount, 1, Math.Min(31, recovery)),
            // Recovery data in memory means one sequential pass over the data (doc/spec.md, Memory and I/O).
            MemoryMB = (int)Math.Clamp(Math.Max(recoveryMB + 64, SinglePassMB(blockSize, recovery, sourceBlocks)), 64, MemoryBudgetMB),
            SinglePass = SinglePassMB(blockSize, recovery, sourceBlocks) <= MemoryBudgetMB && blockSize <= Par2MaxChunk,
        };
    }

    /// <summary>"x.par2", or with a date suffix when that name is taken: "x.2026-12-06.par2", "x.2026-12-06-2.par2".</summary>
    private string FreePar2Name(string par2, HashSet<string> taken)
    {
        if (!taken.Contains(par2) && !_exists(par2)) return par2;
        string stem = par2[..^".par2".Length] + "." + Today.ToString("yyyy-MM-dd");
        for (int i = 1; ; i++)
        {
            var candidate = i == 1 ? stem + ".par2" : $"{stem}-{i}.par2";
            if (!taken.Contains(candidate) && !_exists(candidate)) return candidate;
        }
    }

    private static long Ceil(long a, long b) => (a + b - 1) / b;
    private static long RoundUp4(long v) => (v + 3) / 4 * 4;

    /// <summary>par2cmdline-turbo's largest chunk for single-pass processing (MAX_CHUNK_SIZE).</summary>
    private const long Par2MaxChunk = 32L << 20;

    /// <summary>
    /// Memory (-m) for which par2cmdline-turbo processes a set in one pass and hashes while it does: block size ×
    /// (recovery blocks + 2 transfer buffers + up to 24 staging buffers), see CalculateProcessBlockSize in
    /// external/par2cmdline-turbo/src/par2creator.cpp; plus 16 MB of room.
    /// </summary>
    private static long SinglePassMB(long blockSize, int recoveryBlocks, int sourceBlocks) =>
        Ceil(blockSize * (recoveryBlocks + 2L + Math.Min(24, sourceBlocks + 1)), 1024 * 1024) + 16;

    private static int DefaultMemoryBudgetMB()
    {
        long available = GC.GetGCMemoryInfo().TotalAvailableMemoryBytes;
        return (int)Math.Clamp(available / 4 / (1024 * 1024), 256, 4096);
    }

    private sealed class Group(string path)
    {
        public string Path { get; } = path;
        public List<FsFile> Files { get; } = [];
        public long Bytes { get; set; }

        /// <summary>1, 2, ... when a folder holds more files than one set can (PAR2's block limit); 0 otherwise.</summary>
        public int Part { get; set; }
    }
}

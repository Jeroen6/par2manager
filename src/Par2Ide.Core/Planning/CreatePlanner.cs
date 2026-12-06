using Par2Ide.Core.Catalog;
using Par2Ide.Core.Indexing;

namespace Par2Ide.Core.Planning;

public enum PlanMode
{
    /// <summary>Small folders packed together up to the merge target; a folder over the per-file limit gets a set per
    /// file (doc/spec.md, Auto rule).</summary>
    Auto,
    /// <summary>One set per folder holding its own files only; subfolders get sets of their own, never merged.</summary>
    PerFolder,
    /// <summary>One set per subfolder at <see cref="PlanOptions.Depth"/> below the chosen folder, covering its subtree.</summary>
    PerSubfolder,
    /// <summary>Every file its own set.</summary>
    PerFile,
}

/// <summary>How to group the files of a plan (doc/spec.md, Grouping strategies).</summary>
public sealed record PlanOptions
{
    public PlanMode Mode { get; init; } = PlanMode.Auto;

    /// <summary>For <see cref="PlanMode.PerSubfolder"/>: 1 = direct subfolders, 2 = their subfolders, ...;
    /// 0 = the chosen folder itself as one set.</summary>
    public int Depth { get; init; } = 1;

    /// <summary>Subfolders with a remembered strategy (<see cref="RootConfig.FolderRules"/>) are grouped by it.</summary>
    public bool FollowFolderRules { get; init; } = true;

    public static PlanOptions From(RootConfig config) => new()
    {
        Mode = config.DefaultStrategy,
        Depth = config.SubfolderDepth,
    };
}

public enum PlannedStrategy
{
    PerFile,
    PerFolder,
}

/// <summary>One set the plan would create. Paths are relative to the root with '/' separators.</summary>
public sealed record PlannedSet
{
    public required PlannedStrategy Strategy { get; init; }

    /// <summary>What the auto rule chose; differs from <see cref="Strategy"/> when the user flipped it.</summary>
    public required PlannedStrategy AutoStrategy { get; init; }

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

    /// <summary>Re-planned by hand in the preview (a per-row button).</summary>
    public bool Regrouped { get; init; }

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
/// Plans parity for files that no set covers yet. Existing sets are never touched, so planned sets never
/// overlap them or each other.
/// </summary>
public sealed class CreatePlanner(RootConfig config, Func<string, bool>? fileExists = null)
{
    /// <summary>PAR2 allows 32,768 source blocks; keep a margin for per-file rounding.</summary>
    public const int MaxSourceBlocks = 32_000;

    /// <summary>PAR2's source block limit; a per-file set may use all of it.</summary>
    public const int Par2MaxSourceBlocks = 32_768;

    public const long MinBlockSize = 4096;

    /// <summary>Memory available to one create job, in MB.</summary>
    public int MemoryBudgetMB { get; init; } = DefaultMemoryBudgetMB();

    public DateTime Today { get; init; } = DateTime.Now.Date;

    public RootConfig Config => config;

    private readonly Func<string, bool> _exists = fileExists ?? (_ => false);

    /// <param name="scope">Folder or file to plan for ("" = whole root).</param>
    public CreatePlan Plan(RootIndex index, string scope = "", PlanMode mode = PlanMode.Auto) =>
        Plan(index, scope, new PlanOptions { Mode = mode });

    public CreatePlan Plan(RootIndex index, string scope, PlanOptions options)
    {
        _rootName = RootName(index);
        var files = index.Uncovered
            .Where(f => scope.Length == 0 || f.RelPath == scope || f.RelPath.StartsWith(scope + "/", StringComparison.Ordinal))
            .OrderBy(f => f.RelPath, StringComparer.Ordinal)
            .ToList();
        string scopeFolder = index.Files.ContainsKey(scope) ? RootIndexer.DirName(scope) : scope;
        var taken = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var sets = new List<PlannedSet>();
        var rules = options.FollowFolderRules ? RulesBelow(scopeFolder) : [];
        foreach (var part in files.GroupBy(f => rules.LastOrDefault(r => Under(f.RelPath, r.Path))))
            sets.AddRange(part.Key is { } rule
                ? Build(part.ToList(), rule.Path, rule.Options, taken)
                : Build(part.ToList(), scopeFolder, options, taken));
        return new CreatePlan(sets.OrderBy(s => s.Par2Path, StringComparer.Ordinal).ToList(), config.RedundancyPercent)
        {
            RecoveryFileCount = config.RecoveryFileCount,
            UniformRecoveryFiles = config.UniformRecoveryFiles,
        };
    }

    /// <summary>Folder rules strictly below <paramref name="folder"/>, shallowest first.</summary>
    public IReadOnlyList<FolderRule> RulesBelow(string folder) =>
        config.FolderRules.Where(r => r.Path != folder && Under(r.Path, folder))
            .OrderBy(r => r.Path.Length).ToList();

    /// <summary>
    /// What a plan of <paramref name="folder"/> starts with: the rule for it or for a folder above it (a per-subfolder
    /// depth is counted from the rule's folder, so it is reduced by the levels in between), else the root's default.
    /// </summary>
    public PlanOptions OptionsFor(string folder)
    {
        var rule = config.FolderRules.Where(r => r.Path == folder || Under(folder, r.Path)).MaxBy(r => r.Path.Length);
        if (rule is null) return PlanOptions.From(config);
        if (rule.Mode != PlanMode.PerSubfolder) return rule.Options;
        int between = Segments(folder) - Segments(rule.Path);
        // Below the rule's depth the folder is part of one group: depth 0 keeps it together as one set.
        return rule.Options with { Depth = Math.Max(0, rule.Depth - between) };
    }

    /// <summary>The rule saved for exactly <paramref name="folder"/>, if any.</summary>
    public FolderRule? RuleAt(string folder) => config.FolderRules.FirstOrDefault(r => r.Path == folder);

    private static bool Under(string path, string folder) =>
        folder.Length == 0 || path == folder || path.StartsWith(folder + "/", StringComparison.Ordinal);

    private static int Segments(string folder) => folder.Length == 0 ? 0 : folder.Count(c => c == '/') + 1;

    /// <summary>
    /// Re-plans <paramref name="sets"/> with another strategy (the per-row buttons in the plan preview), relative to
    /// the deepest folder holding all their files; <see cref="PlanMode.Auto"/> here means one set for the row.
    /// Returns the full new plan.
    /// </summary>
    /// <summary>Name of a set at the root: the root folder's own name ("root" when it has none, e.g. a drive).</summary>
    private string _rootName = "root";

    private static string RootName(RootIndex index)
    {
        var name = Path.GetFileName(Path.TrimEndingDirectorySeparator(index.RootPath));
        return string.IsNullOrEmpty(name) || name.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0 ? "root" : name;
    }

    public CreatePlan Regroup(CreatePlan plan, IReadOnlyCollection<PlannedSet> sets, PlanMode target)
    {
        var rest = plan.Sets.Where(s => !sets.Contains(s)).ToList();
        var taken = new HashSet<string>(rest.Select(o => o.Par2Path), StringComparer.OrdinalIgnoreCase);
        var files = sets.SelectMany(s => s.Files).OrderBy(f => f.RelPath, StringComparer.Ordinal).ToList();
        // "Folder" means one set for the row (depth 0 relative to the folder holding its files).
        var options = target == PlanMode.Auto
            ? new PlanOptions { Mode = PlanMode.PerSubfolder, Depth = 0 }
            : new PlanOptions { Mode = target };
        var replaced = Build(files, CommonFolder(files.Select(f => f.RelPath)), options, taken);
        var auto = sets.Select(s => s.AutoStrategy).Distinct().Count() == 1 ? sets.First().AutoStrategy : (PlannedStrategy?)null;
        replaced = replaced.Select(s => s with { AutoStrategy = auto ?? s.Strategy, Regrouped = true }).ToList();
        return plan with { Sets = rest.Concat(replaced).OrderBy(s => s.Par2Path, StringComparer.Ordinal).ToList() };
    }

    /// <summary>The File / Folder toggle: per file, or one set for the row.</summary>
    public CreatePlan Regroup(CreatePlan plan, IReadOnlyCollection<PlannedSet> sets, PlannedStrategy target) =>
        Regroup(plan, sets, target == PlannedStrategy.PerFile ? PlanMode.PerFile : PlanMode.Auto);

    private List<PlannedSet> Build(List<FsFile> files, string scopeFolder, PlanOptions options, HashSet<string> taken)
    {
        var sets = new List<PlannedSet>();
        if (options.Mode == PlanMode.PerFile)
        {
            foreach (var f in files) sets.Add(PerFile(f, taken));
            return sets;
        }

        bool auto = options.Mode == PlanMode.Auto;
        var small = files;

        var groups = new List<Group>();
        var anchors = new HashSet<string>(StringComparer.Ordinal); // per subfolder: the set lives in the subfolder itself
        switch (options.Mode)
        {
            case PlanMode.PerFolder:
                foreach (var dir in small.GroupBy(f => RootIndexer.DirName(f.RelPath)))
                    KeepTogether(dir.Key, dir, groups);
                break;
            case PlanMode.PerSubfolder:
                int depth = Math.Max(0, options.Depth);
                foreach (var sub in small.GroupBy(f => SubfolderKey(f, scopeFolder, depth)))
                {
                    anchors.Add(sub.Key);
                    KeepTogether(sub.Key, sub, groups);
                }
                break;
            default:
                Merge(scopeFolder, small, groups);
                break;
        }
        // Several folder sets in one folder (Auto packing siblings, or a folder split by PAR2's limits) are numbered.
        foreach (var same in groups.Where(g => !(auto && g.Files.Count == 1))
                     .GroupBy(g => anchors.Contains(g.Path) ? g.Path : CommonFolder(g.Files.Select(f => f.RelPath)))
                     .Where(x => x.Count() > 1))
        {
            int part = 1;
            foreach (var g in same.OrderBy(g => g.Files.Min(f => f.RelPath), StringComparer.Ordinal)) g.Part = part++;
        }
        foreach (var g in groups.OrderBy(g => g.Files[0].RelPath, StringComparer.Ordinal))
            // Auto turns a group of one file into a per-file set; the explicit strategies name a set after its folder,
            // however many files it holds (a season folder is always <folder>.par2).
            sets.Add(auto && g.Files.Count == 1
                ? PerFile(g.Files[0], taken)
                : PerFolder(g, taken, anchors.Contains(g.Path) ? g.Path : null));
        return sets;
    }

    /// <summary>
    /// The folder at <paramref name="depth"/> below the scope that holds the file, or the file's own folder when it
    /// sits higher up (loose files form a set per folder).
    /// </summary>
    private static string SubfolderKey(FsFile f, string scopeFolder, int depth)
    {
        var dir = RootIndexer.DirName(f.RelPath);
        var below = scopeFolder.Length == 0 ? dir : dir == scopeFolder ? "" : dir[(scopeFolder.Length + 1)..];
        var segs = below.Length == 0 ? [] : below.Split('/');
        if (segs.Length < depth) return dir;
        if (depth == 0) return scopeFolder;
        var key = string.Join('/', segs[..depth]);
        return scopeFolder.Length == 0 ? key : scopeFolder + "/" + key;
    }

    /// <summary>
    /// One set for <paramref name="files"/>, however large: the folder-set cap only limits what Auto merges. Only
    /// PAR2's block limit can force a split (more files than source blocks), and then the files are merged the auto way.
    /// </summary>
    private void KeepTogether(string key, IEnumerable<FsFile> files, List<Group> groups)
    {
        var list = files.ToList();
        if (list.Count > MaxSourceBlocks)
        {
            Merge(key, list, groups);
            return;
        }
        var g = new Group(key) { Bytes = list.Sum(f => f.Size) };
        g.Files.AddRange(list);
        groups.Add(g);
    }

    /// <summary>
    /// The Auto rule for <paramref name="files"/> (all at or below <paramref name="top"/>): a file of 16 GB or more is
    /// a set of its own; a folder whose own files exceed 200 GB gets a set per file; otherwise small folders are packed
    /// together until a set reaches the merge target (512 MB), and a folder at or over it is a set of its own, with
    /// its small subfolders.
    /// </summary>
    private void Merge(string top, IEnumerable<FsFile> files, List<Group> groups)
    {
        var tree = new Folder("");
        foreach (var f in files) tree.Find(RootIndexer.DirName(f.RelPath)).Files.Add(f);
        if (Collect(tree.Find(top), groups) is { Files.Count: > 0 } rest) groups.Add(rest);
    }

    /// <returns>The folder's still-open group (below the merge target), for its parent to pack; null when none.</returns>
    private Group? Collect(Folder folder, List<Group> closed)
    {
        int maxFiles = Math.Min(config.FolderSetMaxFiles, MaxSourceBlocks);

        // Items to pack, subfolders first (name order) and the folder's own files last, so that a folder's small
        // subfolders (Subs/, Extras/) end up in the folder's own set.
        var items = new List<Group>();
        foreach (var child in folder.Children.Values.OrderBy(c => c.Path, StringComparer.Ordinal))
            if (Collect(child, closed) is { Files.Count: > 0 } open) items.Add(open);

        var own = folder.Files.OrderBy(f => f.RelPath, StringComparer.Ordinal).ToList();
        void Alone(FsFile f)
        {
            var single = new Group(folder.Path) { Bytes = f.Size };
            single.Files.Add(f);
            closed.Add(single);
        }
        if (own.Sum(f => f.Size) > config.PerFileFolderBytes)
        {
            // Too heavy for one set (a season of REMUX episodes): a set per file.
            foreach (var f in own) Alone(f);
        }
        else
        {
            // A large file gets a set of its own; the rest of the folder stays together.
            foreach (var f in own.Where(f => f.Size >= config.LargeFileBytes)) Alone(f);
            own = own.Where(f => f.Size < config.LargeFileBytes).ToList();
            foreach (var chunk in own.Chunk(maxFiles))
            {
                var g = new Group(folder.Path) { Bytes = chunk.Sum(f => f.Size) };
                g.Files.AddRange(chunk);
                items.Add(g);
            }
        }

        Group? bin = null;
        foreach (var item in items)
        {
            if (bin is not null && (bin.Bytes + item.Bytes > config.PerFileFolderBytes || bin.Files.Count + item.Files.Count > maxFiles))
            {
                closed.Add(bin);
                bin = null;
            }
            bin ??= new Group(folder.Path);
            bin.Files.AddRange(item.Files);
            bin.Bytes += item.Bytes;
            if (bin.Bytes >= config.MergeTargetBytes || bin.Files.Count >= maxFiles)
            {
                closed.Add(bin); // big enough: a set of its own
                bin = null;
            }
        }
        return bin;
    }

    private PlannedSet PerFile(FsFile f, HashSet<string> taken)
    {
        int target = Math.Clamp(config.SourceBlocksPerFile, 1, Par2MaxSourceBlocks);
        long blockSize = Math.Max(MinBlockSize, RoundUp4(Ceil(f.Size, target)));
        int source = (int)Math.Max(1, Ceil(f.Size, blockSize));
        return Make(PlannedStrategy.PerFile, RootIndexer.DirName(f.RelPath), f.RelPath + ".par2", [f], blockSize, source, taken);
    }

    /// <param name="anchor">Folder to put the set in; default: the deepest folder holding all its files.</param>
    private PlannedSet PerFolder(Group g, HashSet<string> taken, string? anchor = null)
    {
        g.Files.Sort((a, b) => string.CompareOrdinal(a.RelPath, b.RelPath));
        string baseFolder = anchor ?? CommonFolder(g.Files.Select(f => f.RelPath));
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
            AutoStrategy = strategy,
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

    private static string CommonFolder(IEnumerable<string> paths)
    {
        string[]? common = null;
        foreach (var p in paths)
        {
            var dir = RootIndexer.DirName(p).Split('/', StringSplitOptions.RemoveEmptyEntries);
            if (common is null) { common = dir; continue; }
            int n = 0;
            while (n < common.Length && n < dir.Length && common[n] == dir[n]) n++;
            common = common[..n];
        }
        return common is null ? "" : string.Join('/', common);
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

    private sealed class Folder(string path)
    {
        public string Path { get; } = path;
        public List<FsFile> Files { get; } = [];
        public SortedDictionary<string, Folder> Children { get; } = new(StringComparer.Ordinal);

        public Folder Find(string rel)
        {
            if (rel.Length == 0) return this;
            var node = this;
            foreach (var seg in rel.Split('/'))
            {
                if (!node.Children.TryGetValue(seg, out var next))
                    node.Children[seg] = next = new Folder(node.Path.Length == 0 ? seg : node.Path + "/" + seg);
                node = next;
            }
            return node;
        }
    }

    private sealed class Group(string path)
    {
        public string Path { get; } = path;
        public List<FsFile> Files { get; } = [];
        public long Bytes { get; set; }

        /// <summary>1, 2, ... when several folder sets end up in the same folder; 0 otherwise.</summary>
        public int Part { get; set; }
    }
}

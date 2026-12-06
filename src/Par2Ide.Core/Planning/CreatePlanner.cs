using Par2Ide.Core.Catalog;
using Par2Ide.Core.Indexing;

namespace Par2Ide.Core.Planning;

public enum PlanMode
{
    /// <summary>Large files per file, small files in capped, recursive folder sets (doc/spec.md, Auto rule).</summary>
    Auto,
    /// <summary>Every file its own set.</summary>
    PerFile,
    /// <summary>All files in capped, recursive folder sets; a file larger than the cap still gets its own set.</summary>
    PerFolder,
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

    public long ParityBytes => RecoveryBlocks * BlockSize;
}

public sealed record CreatePlan(IReadOnlyList<PlannedSet> Sets, int RedundancyPercent)
{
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

    /// <summary>Source blocks for large per-file sets: large reads at modest memory, plenty for bitrot.</summary>
    public const int LargeFileBlocks = 2_000;

    public const long MinBlockSize = 4096;

    /// <summary>Memory available to one create job, in MB.</summary>
    public int MemoryBudgetMB { get; init; } = DefaultMemoryBudgetMB();

    public DateTime Today { get; init; } = DateTime.Now.Date;

    public RootConfig Config => config;

    private readonly Func<string, bool> _exists = fileExists ?? (_ => false);

    /// <param name="scope">Folder or file to plan for ("" = whole root).</param>
    public CreatePlan Plan(RootIndex index, string scope = "", PlanMode mode = PlanMode.Auto)
    {
        var files = index.Uncovered
            .Where(f => scope.Length == 0 || f.RelPath == scope || f.RelPath.StartsWith(scope + "/", StringComparison.Ordinal))
            .OrderBy(f => f.RelPath, StringComparer.Ordinal)
            .ToList();
        long threshold = mode switch
        {
            PlanMode.PerFile => 0,
            PlanMode.PerFolder => long.MaxValue,
            _ => config.PerFileThresholdBytes,
        };

        var taken = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var sets = new List<PlannedSet>();

        foreach (var f in files.Where(f => f.Size >= threshold || f.Size > config.FolderSetMaxBytes))
            sets.Add(PerFile(f, taken));

        var small = files.Where(f => f.Size < threshold && f.Size <= config.FolderSetMaxBytes).ToList();
        if (small.Count > 0)
        {
            var tree = new Folder("");
            foreach (var f in small) tree.Find(RootIndexer.DirName(f.RelPath)).Files.Add(f);
            var groups = new List<Group>();
            var top = Collect(tree, groups);
            if (top.Files.Count > 0) groups.Add(top);
            foreach (var g in groups.OrderBy(g => g.Files[0].RelPath, StringComparer.Ordinal))
                sets.Add(g.Files.Count == 1 && mode != PlanMode.PerFolder ? PerFile(g.Files[0], taken) : PerFolder(g, taken));
        }

        return new CreatePlan(sets.OrderBy(s => s.Par2Path, StringComparer.Ordinal).ToList(), config.RedundancyPercent);
    }

    /// <summary>
    /// Re-plans <paramref name="sets"/> with another strategy (the File / Folder toggle in the plan preview):
    /// per file gives one set per file, per folder one set for all their files. Returns the full new plan.
    /// </summary>
    public CreatePlan Regroup(CreatePlan plan, IReadOnlyCollection<PlannedSet> sets, PlannedStrategy target)
    {
        var rest = plan.Sets.Where(s => !sets.Contains(s)).ToList();
        var taken = new HashSet<string>(rest.Select(o => o.Par2Path), StringComparer.OrdinalIgnoreCase);
        var auto = sets.Select(s => s.AutoStrategy).Distinct().Count() == 1 ? sets.First().AutoStrategy : target;
        var files = sets.SelectMany(s => s.Files).ToList();
        IEnumerable<PlannedSet> replaced;
        if (target == PlannedStrategy.PerFile)
            replaced = files.Select(f => PerFile(f, taken) with { AutoStrategy = auto }).ToList();
        else
        {
            var group = new Group("") { Bytes = files.Sum(f => f.Size) };
            group.Files.AddRange(files);
            replaced = [PerFolder(group, taken) with { AutoStrategy = auto }];
        }
        return plan with { Sets = rest.Concat(replaced).OrderBy(s => s.Par2Path, StringComparer.Ordinal).ToList() };
    }

    private Group Collect(Folder folder, List<Group> closed)
    {
        // A folder whose own files exceed the cap is split into numbered parts, in name order.
        var group = new Group(folder.Path);
        var parts = new List<Group>();
        foreach (var f in folder.Files.OrderBy(f => f.RelPath, StringComparer.Ordinal))
        {
            if (group.Files.Count > 0 && (group.Bytes + f.Size > config.FolderSetMaxBytes || group.Files.Count + 1 > config.FolderSetMaxFiles))
            {
                parts.Add(group);
                group = new Group(folder.Path);
            }
            group.Files.Add(f);
            group.Bytes += f.Size;
        }
        if (parts.Count > 0)
        {
            parts.Add(group);
            for (int i = 0; i < parts.Count; i++) parts[i].Part = i + 1;
            closed.AddRange(parts[..^1]);
            group = parts[^1];
        }

        // Absorb the smallest child groups first; a child that no longer fits becomes a set of its own.
        var children = folder.Children.Values.Select(c => Collect(c, closed)).Where(g => g.Files.Count > 0)
            .OrderBy(g => g.Bytes).ThenBy(g => g.Path, StringComparer.Ordinal);
        foreach (var child in children)
        {
            if (group.Bytes + child.Bytes <= config.FolderSetMaxBytes && group.Files.Count + child.Files.Count <= config.FolderSetMaxFiles)
            {
                group.Files.AddRange(child.Files);
                group.Bytes += child.Bytes;
            }
            else closed.Add(child);
        }

        // A full group closes here, so its parent starts fresh.
        if (group.Part > 0 || group.Bytes >= config.FolderSetMaxBytes || group.Files.Count >= config.FolderSetMaxFiles)
        {
            closed.Add(group);
            return new Group(folder.Path);
        }
        return group;
    }

    private PlannedSet PerFile(FsFile f, HashSet<string> taken)
    {
        long blockSize = Math.Max(MinBlockSize, RoundUp4(Ceil(f.Size, LargeFileBlocks)));
        int source = (int)Math.Max(1, Ceil(f.Size, blockSize));
        return Make(PlannedStrategy.PerFile, RootIndexer.DirName(f.RelPath), f.RelPath + ".par2", [f], blockSize, source, taken);
    }

    private PlannedSet PerFolder(Group g, HashSet<string> taken)
    {
        g.Files.Sort((a, b) => string.CompareOrdinal(a.RelPath, b.RelPath));
        string baseFolder = CommonFolder(g.Files.Select(f => f.RelPath));
        string name = baseFolder.Length == 0 ? "root" : RootIndexer.FileName(baseFolder);
        if (g.Part > 0) name += $".part{g.Part}";
        string par2 = (baseFolder.Length == 0 ? "" : baseFolder + "/") + name + ".par2";

        // Smallest block size (multiple of 4 KB steps) that keeps the set within the PAR2 block limit.
        long blockSize = Math.Max(MinBlockSize, RoundUp4(Ceil(g.Bytes, MaxSourceBlocks)));
        long Blocks(long bs) => g.Files.Sum(f => Math.Max(1, Ceil(f.Size, bs)));
        while (Blocks(blockSize) > MaxSourceBlocks) blockSize *= 2;
        return Make(PlannedStrategy.PerFolder, baseFolder, par2, g.Files, blockSize, (int)Blocks(blockSize), taken);
    }

    private PlannedSet Make(PlannedStrategy strategy, string baseFolder, string par2, IReadOnlyList<FsFile> files,
        long blockSize, int sourceBlocks, HashSet<string> taken)
    {
        par2 = FreePar2Name(par2, taken);
        taken.Add(par2);
        int recovery = (int)Math.Max(1, Math.Ceiling(sourceBlocks * config.RedundancyPercent / 100.0));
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
            // Recovery data in memory means one sequential pass over the data (doc/spec.md, Memory and I/O).
            MemoryMB = (int)Math.Clamp(recoveryMB + 64, 64, MemoryBudgetMB),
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

        /// <summary>1, 2, ... when a folder's own files were split over several sets; 0 otherwise.</summary>
        public int Part { get; set; }
    }
}

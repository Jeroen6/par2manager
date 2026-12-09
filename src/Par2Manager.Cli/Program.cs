using System.Globalization;
using Par2Manager.Core;
using Par2Manager.Core.Catalog;
using Par2Manager.Core.Engine;
using Par2Manager.Core.Indexing;
using Par2Manager.Core.Operations;
using Par2Manager.Core.Planning;

namespace Par2Manager.Cli;

internal static class Program
{
    private const string Usage = """
        usage:
          par2manager index <root> [--sets] [--files]   index the root, store it in <root>/.par2manager, show the tree
          par2manager verify <root> [path]               verify every set covering path (default: whole root)
          par2manager repair <root> [path]               repair damaged sets covering path
          par2manager plan <root> [path] [strategy]          show the sets create would write
          par2manager create <root> [path] [strategy] [--yes] create parity for files without it
            strategy: --per-folder | --per-file (default: the root's setting), with the exceptions ticked as in
            the root's settings; untick with --no-large-files, --no-large-folders (per folder), --no-small-folders
            (per file)
          par2manager config <root> [--media hdd|ssd|network|unknown] [--verify-days N]
        """;

    private static int Main(string[] args)
    {
        CultureInfo.CurrentCulture = CultureInfo.InvariantCulture;
        if (args.Length < 2 || !Directory.Exists(args[1]))
        {
            Console.Error.WriteLine(Usage);
            return 2;
        }
        try
        {
            return args[0] switch
            {
                "index" => Index(args[1], args.Contains("--sets"), args.Contains("--files")),
                "config" => Config(args[1], args.Skip(2).ToArray()),
                "verify" => Verify(args[1], args.Length > 2 ? args[2] : "").GetAwaiter().GetResult(),
                "repair" => Repair(args[1], args.Length > 2 ? args[2] : "").GetAwaiter().GetResult(),
                "plan" => Create(args[1], args.Skip(2).ToArray(), execute: false).GetAwaiter().GetResult(),
                "create" => Create(args[1], args.Skip(2).ToArray(), execute: true).GetAwaiter().GetResult(),
                _ => Fail(Usage),
            };
        }
        catch (RootInUseException e)
        {
            return Fail(e.Message);
        }
    }

    private static ICatalogStoreFactory Factory() =>
#if NO_SQLITE
        new InMemoryCatalogStoreFactory();
#else
        new Par2Manager.Catalog.Sqlite.SqliteCatalogStoreFactory();
#endif

    private static int Index(string root, bool showSets, bool showFiles)
    {
        using var catalog = CatalogFolder.Open(root, Factory());
        var index = catalog.Index();
        var now = DateTime.UtcNow;
        var tree = CoverageTree.Build(index, catalog.HealthContext(now));

        Console.WriteLine($"Root      {index.RootPath}   ({catalog.Config.Media}, verify every {catalog.Config.VerifyIntervalDays} days)");
        Console.WriteLine($"Catalog   {catalog.Directory}{(catalog.IsFallbackLocation ? "  (root not writable: app-data fallback)" : "")}, {Describe(catalog.OpenState)}" +
                          (catalog.CorruptLogLines > 0 ? $", {catalog.CorruptLogLines} unreadable log lines skipped" : ""));
        Console.WriteLine($"Indexed   {index.Files.Count} files, {index.Sets.Count} sets in {index.Duration.TotalMilliseconds:0} ms");
        Console.WriteLine($"Health    {Icon(tree.Health)} {Label(tree.Health)}: {tree.DamagedCount} damaged, {tree.MissingCount} gone, " +
                          $"{tree.ChangedCount} changed, {tree.NeverVerifiedCount} never verified, {tree.FileCount - tree.CoveredCount} without parity");
        Console.WriteLine();

        if (showSets) PrintSets(index, now);

        Console.WriteLine($"{"",-2}{"Name",-40} {"Made",-14} Checked");
        Print(tree, 0, showFiles, now);
        Console.WriteLine();
        Console.WriteLine("✓ intact  ? never verified  # verify overdue  Δ changed  ○ no parity  ∅ file gone  ✗ damaged");
        return tree.Health >= Health.Gone ? 1 : 0;
    }

    private static Par2Engine? Engine()
    {
        var engine = Par2Engine.Locate();
        if (engine is null)
            Console.Error.WriteLine("par2 engine not found: build it with tools/build-par2.* or set PAR2_EXE.");
        return engine;
    }

    private static string RelPath(string root, string path)
    {
        if (path.Length == 0) return "";
        var full = Path.IsPathRooted(path) ? path : Path.Combine(Path.GetFullPath(root), path);
        return Path.GetRelativePath(Path.GetFullPath(root), Path.GetFullPath(full)).Replace('\\', '/').TrimEnd('/') is var r && r == "." ? "" : r;
    }

    private static async Task<int> Verify(string root, string path)
    {
        if (Engine() is not { } engine) return 2;
        using var catalog = CatalogFolder.Open(root, Factory());
        var index = catalog.Index();
        var rel = RelPath(root, path);
        var sets = VerifyService.SetsUnder(index, rel);
        Console.WriteLine($"Verifying {sets.Count} sets under '{(rel.Length == 0 ? "." : rel)}' with {await engine.VersionAsync()}");
        var service = new VerifyService(catalog, engine);
        int damaged = 0, failed = 0, n = 0;
        foreach (var set in sets)
        {
            n++;
            var progress = new ConsoleProgress($"[{n}/{sets.Count}] {set.Par2Files[0]}");
            var run = await service.VerifySetAsync(set, progress, index: index);
            progress.Clear();
            var o = run.Record.Outcome;
            if (o == VerifyOutcome.Damaged) damaged++;
            if (o == VerifyOutcome.Failed) failed++;
            Console.WriteLine($"{(o == VerifyOutcome.Ok ? "✓" : "✗")} {set.Par2Files[0]}  {Describe(run)}");
            foreach (var m in run.Engine.Matches)
                Console.WriteLine($"    renamed  {m.FoundName} (was {m.TargetName})");
            foreach (var f in run.Engine.Problems.Where(p => !run.Engine.Matches.Any(m => m.TargetName == p.Name)))
                Console.WriteLine($"    {f.Status.ToString().ToLowerInvariant(),-8} {f.Name}{(f.BlocksTotal is { } t ? $" ({f.BlocksFound} of {t} blocks)" : "")}");
        }
        Console.WriteLine($"{sets.Count - damaged - failed} ok, {damaged} damaged, {failed} failed");
        return damaged + failed > 0 ? 1 : 0;
    }

    private static async Task<int> Repair(string root, string path)
    {
        if (Engine() is not { } engine) return 2;
        using var catalog = CatalogFolder.Open(root, Factory());
        var index = catalog.Index();
        var latest = catalog.Store.LatestVerifies();
        var rel = RelPath(root, path);
        var sets = VerifyService.SetsUnder(index, rel)
            .Where(s => s.Members.Any(m => m.Status == MemberStatus.Missing)
                        || (latest.TryGetValue(s.RecoverySetId, out var v) && v.Outcome == VerifyOutcome.Damaged))
            .ToList();
        if (sets.Count == 0)
        {
            Console.WriteLine("Nothing to repair: no set is known to be damaged. Run verify first.");
            return 0;
        }
        var service = new RepairService(catalog, engine);
        int failed = 0;
        foreach (var set in sets)
        {
            var progress = new ConsoleProgress(set.Par2Files[0]);
            var outcome = await service.RepairSetAsync(set, progress, index: index);
            progress.Clear();
            if (outcome.Success)
            {
                Console.WriteLine($"✓ {set.Par2Files[0]}  repaired {outcome.Repaired.Count} file(s)");
                foreach (var k in outcome.KeptOriginals) Console.WriteLine($"    kept damaged original: {k}");
            }
            else
            {
                failed++;
                Console.WriteLine($"✗ {set.Par2Files[0]}  {Describe(outcome.Run)}");
            }
        }
        return failed > 0 ? 1 : 0;
    }

    private static async Task<int> Create(string root, string[] opts, bool execute)
    {
        var path = opts.FirstOrDefault(o => !o.StartsWith("--", StringComparison.Ordinal)) ?? "";
        using var catalog = CatalogFolder.Open(root, Factory());
        var options = PlanOptions.From(catalog.Config);
        foreach (var o in opts)
        {
            if (o == "--per-file") options = options with { Mode = PlanMode.PerFile };
            else if (o == "--per-folder") options = options with { Mode = PlanMode.PerFolder };
            else if (o == "--no-large-files") options = options with { ExceptLargeFiles = false };
            else if (o == "--no-large-folders") options = options with { ExceptLargeFolders = false };
            else if (o == "--no-small-folders") options = options with { SmallFoldersTogether = false };
        }
        var index = catalog.Index();
        var planner = new CreatePlanner(catalog.Config, rel => File.Exists(Path.Combine(catalog.RootPath, rel)));
        var plan = planner.Plan(index, RelPath(root, path), options);
        if (plan.Sets.Count == 0)
        {
            Console.WriteLine("Every file already has parity.");
            return 0;
        }

        Console.WriteLine($"{"Set",-56} {"Strategy",-10} {"Files",6} {"Data",10} {"Block",9} {"Parity",10}");
        foreach (var s in plan.Sets)
            Console.WriteLine($"{s.Par2Path,-56} {(s.Strategy == PlannedStrategy.PerFile ? "file" : "folder"),-10} {s.Files.Count,6} " +
                              $"{Size(s.DataBytes),10} {Size(s.BlockSize),9} {Size(s.ParityBytes),10}");
        long? left = VolumeSpace.Available(catalog.RootPath) - plan.ParityBytes;
        Console.WriteLine($"{plan.Sets.Count} sets, {plan.FileCount} files, {Size(plan.DataBytes)} data, {Size(plan.ParityBytes)} parity " +
                          $"at {plan.RedundancyPercent}%; free space after: " +
                          (left is null ? "unknown" : left < 0 ? "DOES NOT FIT, short " + Size(-left.Value) : Size(left.Value)));
        if (!execute) return 0;
        if (left < 0) return 1;

        if (!opts.Contains("--yes"))
        {
            if (Console.IsInputRedirected)
            {
                Console.Error.WriteLine("Add --yes to create without asking.");
                return 2;
            }
            Console.Write($"Create {plan.Sets.Count} sets? [y/N] ");
            if (!string.Equals(Console.ReadLine()?.Trim(), "y", StringComparison.OrdinalIgnoreCase)) return 0;
        }
        if (Engine() is not { } engine) return 2;

        var service = new CreateService(catalog, engine);
        int failed = 0, n = 0;
        foreach (var s in plan.Sets)
        {
            n++;
            var progress = new ConsoleProgress($"[{n}/{plan.Sets.Count}] {s.Par2Path}");
            var created = await service.CreateSetAsync(s, plan, progress);
            progress.Clear();
            if (created.Success) Console.WriteLine($"✓ {s.Par2Path}  ({created.Engine.Duration.TotalSeconds:0.0} s)");
            else
            {
                failed++;
                Console.WriteLine($"✗ {s.Par2Path}  {created.Problem}");
            }
        }
        catalog.Index();
        Console.WriteLine($"{plan.Sets.Count - failed} created, {failed} failed. New sets show as never verified until the first verify.");
        return failed > 0 ? 1 : 0;
    }

    private static string Describe(SetRunResult run)
    {
        var r = run.Engine;
        return run.Record.Outcome switch
        {
            VerifyOutcome.Ok => $"ok ({r.Duration.TotalSeconds:0.0} s)",
            VerifyOutcome.Damaged when r.ExitCode == Par2ExitCode.RepairNotPossible =>
                $"damaged, NOT repairable: {r.RecoveryBlocksShort} recovery blocks short",
            VerifyOutcome.Damaged => $"damaged, repairable: {r.DamagedBlocks} bad blocks, {r.RecoveryBlocksAvailable} recovery blocks available",
            _ => $"failed: exit {(int)r.ExitCode} ({r.ExitCode})",
        };
    }

    /// <summary>One status line, rewritten in place.</summary>
    private sealed class ConsoleProgress(string label) : IProgress<Par2Progress>
    {
        private readonly bool _interactive = !Console.IsOutputRedirected;
        public void Report(Par2Progress p)
        {
            if (_interactive) Console.Write($"\r  {label}  {p.Phase} {p.Percent,5:0.0}%   ");
        }
        public void Clear()
        {
            if (_interactive) Console.Write("\r" + new string(' ', Math.Min(Console.WindowWidth - 1, label.Length + 30)) + "\r");
        }
    }

    private static int Config(string root, string[] opts)
    {
        using var catalog = CatalogFolder.Open(root, Factory());
        var c = catalog.Config;
        for (int i = 0; i + 1 < opts.Length; i += 2)
        {
            c = opts[i] switch
            {
                "--media" => c with { Media = Enum.Parse<StorageMedia>(opts[i + 1], ignoreCase: true) },
                "--verify-days" => c with { VerifyIntervalDays = int.Parse(opts[i + 1], CultureInfo.InvariantCulture) },
                _ => throw new ArgumentException($"unknown option {opts[i]}"),
            };
        }
        if (c != catalog.Config) catalog.UpdateConfig(c);
        Console.WriteLine(File.ReadAllText(catalog.ConfigPath));
        return 0;
    }

    private static void PrintSets(RootIndex index, DateTime now)
    {
        Console.WriteLine("Sets");
        foreach (var s in index.Sets)
        {
            Console.WriteLine($"  {s.RecoverySetId.ToShortString()}  {s.Par2Files[0]}");
            Console.WriteLine($"      {s.Strategy}, base '{s.BasePath}', {s.Members.Count} files, {Size(s.DataBytes)}, " +
                              $"{Size(s.SliceSize)} blocks, {s.SourceBlocks} source / {s.RecoveryBlocks} recovery, " +
                              $"made {RelativeTime.Format(s.CreatedUtcApprox, now)} by {s.Creator ?? "?"}");
            if (!s.HasMainPacket) Console.WriteLine("      ! no main packet");
            if (s.DamagedPackets > 0) Console.WriteLine($"      ! {s.DamagedPackets} damaged packets in the par2 files");
            if (s.UndescribedFiles > 0) Console.WriteLine($"      ! {s.UndescribedFiles} files without description");
            foreach (var m in s.Members.Where(m => m.Status != MemberStatus.Covered || m.NameDecodedWithFallback))
                Console.WriteLine($"      - {m.Name}: {m.Status}{(m.NameDecodedWithFallback ? ", name not UTF-8" : "")}");
        }
        foreach (var u in index.UnreadablePar2Files) Console.WriteLine($"  unreadable: {u}");
        Console.WriteLine();
    }

    private static void Print(FolderNode node, int depth, bool showFiles, DateTime now)
    {
        string pad = new(' ', depth * 2);
        string name = node.RelPath.Length == 0 ? "." : node.Name + "/";
        string made = RelativeTime.Format(node.OldestSetCreatedUtc, now, none: "—");
        string checkedText = node.CoveredCount == 0 ? "—" : node.NeverVerifiedCount > 0 ? "never" : RelativeTime.Format(node.OldestVerifiedUtc, now);
        Console.WriteLine($"{(node.HasData ? Icon(node.Health) : " ")} {(pad + name),-40} {made,-14} {checkedText}");
        foreach (var child in node.Folders.Values) Print(child, depth + 1, showFiles, now);
        if (!showFiles) return;
        foreach (var f in node.Files.Where(f => !f.Excluded))
        {
            string fileName = f.RelPath[(f.RelPath.LastIndexOf('/') + 1)..];
            var set = f.MissingFrom ?? f.Sets.FirstOrDefault();
            string fMade = set is null ? "—" : RelativeTime.Format(set.CreatedUtcApprox, now);
            string fChecked = set is null ? "—" : RelativeTime.Format(f.LastVerifiedUtc, now);
            string note = f.Sets.Count > 1 ? "  (in 2+ sets)" : "";
            Console.WriteLine($"{Icon(f.Health)} {(pad + "  " + fileName),-40} {fMade,-14} {fChecked}{note}");
        }
    }

    private static string Icon(Health h) => h switch
    {
        Health.Intact => "✓",
        Health.Unverified => "?",
        Health.Overdue => "#",
        Health.Changed => "Δ",
        Health.NoParity => "○",
        Health.Gone => "∅",
        Health.Damaged => "✗",
        _ => " ",
    };

    private static string Label(Health h) => h switch
    {
        Health.Unverified => "never verified",
        Health.Overdue => "verify overdue",
        Health.NoParity => "no parity",
        Health.Gone => "file gone",
        _ => h.ToString().ToLowerInvariant(),
    };

    private static string Describe(CatalogOpenState s) => s switch
    {
        CatalogOpenState.Opened => "opened",
        CatalogOpenState.Created => "created",
        CatalogOpenState.RestoredFromBackup => "WAS DAMAGED, restored from backup",
        CatalogOpenState.RebuiltFromLog => "rebuilt, verify history replayed from events.jsonl",
        _ => s.ToString(),
    };

    private static int Fail(string msg)
    {
        Console.Error.WriteLine(msg);
        return 2;
    }

    private static string Size(long b) => b switch
    {
        < 1024 => $"{b} B",
        < 1024 * 1024 => $"{b / 1024.0:0.#} KB",
        < 1024L * 1024 * 1024 => $"{b / 1048576.0:0.#} MB",
        _ => $"{b / 1073741824.0:0.##} GB",
    };
}

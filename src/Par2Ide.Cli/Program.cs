using System.Globalization;
using Par2Ide.Core;
using Par2Ide.Core.Catalog;
using Par2Ide.Core.Indexing;

namespace Par2Ide.Cli;

internal static class Program
{
    private const string Usage = """
        usage:
          par2ide index <root> [--sets] [--files]   index the root, store it in <root>/.paride, show the tree
          par2ide config <root> [--media hdd|ssd|network|unknown] [--verify-days N]
        """;

    private static int Main(string[] args)
    {
        CultureInfo.CurrentCulture = CultureInfo.InvariantCulture;
        if (args.Length < 2 || !Directory.Exists(args[1]))
        {
            Console.Error.WriteLine(Usage);
            return 2;
        }
        return args[0] switch
        {
            "index" => Index(args[1], args.Contains("--sets"), args.Contains("--files")),
            "config" => Config(args[1], args.Skip(2).ToArray()),
            _ => Fail(Usage),
        };
    }

    private static ICatalogStoreFactory Factory() =>
#if NO_SQLITE
        new InMemoryCatalogStoreFactory();
#else
        new Par2Ide.Catalog.Sqlite.SqliteCatalogStoreFactory();
#endif

    private static int Index(string root, bool showSets, bool showFiles)
    {
        using var paride = ParideFolder.Open(root, Factory());
        var index = paride.Index();
        var now = DateTime.UtcNow;
        var tree = CoverageTree.Build(index, paride.HealthContext(now));

        Console.WriteLine($"Root      {index.RootPath}   ({paride.Config.Media}, verify every {paride.Config.VerifyIntervalDays} days)");
        Console.WriteLine($"Catalog   {paride.Directory}{(paride.IsFallbackLocation ? "  (root not writable: app-data fallback)" : "")}, {Describe(paride.OpenState)}" +
                          (paride.CorruptLogLines > 0 ? $", {paride.CorruptLogLines} unreadable log lines skipped" : ""));
        Console.WriteLine($"Indexed   {index.Files.Count} files, {index.Sets.Count} sets in {index.Duration.TotalMilliseconds:0} ms");
        Console.WriteLine($"Health    {Icon(tree.Health)} {Label(tree.Health)}: {tree.DamagedCount} damaged, {tree.MissingCount} gone, " +
                          $"{tree.ChangedCount} changed, {tree.NeverVerifiedCount} never verified, {tree.FileCount - tree.CoveredCount} without parity");
        Console.WriteLine();

        if (showSets) PrintSets(index, now);

        Console.WriteLine($"{"",-2}{"Name",-40} {"Made",-14} Checked");
        Print(tree, 0, showFiles, now);
        Console.WriteLine();
        Console.WriteLine("✓ intact   ~ dirty (changed, or not verified in time)   ✗ damaged or gone   ○ missing parity");
        return tree.Health == Health.Damaged ? 1 : 0;
    }

    private static int Config(string root, string[] opts)
    {
        using var paride = ParideFolder.Open(root, Factory());
        var c = paride.Config;
        for (int i = 0; i + 1 < opts.Length; i += 2)
        {
            c = opts[i] switch
            {
                "--media" => c with { Media = Enum.Parse<StorageMedia>(opts[i + 1], ignoreCase: true) },
                "--verify-days" => c with { VerifyIntervalDays = int.Parse(opts[i + 1], CultureInfo.InvariantCulture) },
                _ => throw new ArgumentException($"unknown option {opts[i]}"),
            };
        }
        if (c != paride.Config) paride.UpdateConfig(c);
        Console.WriteLine(File.ReadAllText(paride.ConfigPath));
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
            string note = !f.OnDisk ? "  (gone from disk)" : f.DirtyReason == DirtyReason.Changed ? "  (changed)" : f.Sets.Count > 1 ? "  (in 2+ sets)" : "";
            Console.WriteLine($"{Icon(f.Health)} {(pad + "  " + fileName),-40} {fMade,-14} {fChecked}{note}");
        }
    }

    private static string Icon(Health h) => h switch
    {
        Health.Intact => "✓",
        Health.Dirty => "~",
        Health.Damaged => "✗",
        Health.MissingParity => "○",
        _ => "?",
    };

    private static string Label(Health h) => h switch
    {
        Health.MissingParity => "missing parity",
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

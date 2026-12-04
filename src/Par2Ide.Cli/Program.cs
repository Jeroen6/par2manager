using System.Globalization;
using Par2Ide.Core.Indexing;

namespace Par2Ide.Cli;

internal static class Program
{
    private static int Main(string[] args)
    {
        CultureInfo.CurrentCulture = CultureInfo.InvariantCulture;
        if (args.Length < 2 || args[0] != "index")
        {
            Console.Error.WriteLine("usage: par2ide index <root> [--files] [--sets]");
            return 2;
        }
        string root = args[1];
        bool showFiles = args.Contains("--files");
        bool showSets = args.Contains("--sets");
        if (!Directory.Exists(root))
        {
            Console.Error.WriteLine($"not a folder: {root}");
            return 2;
        }

        var index = RootIndexer.Index(root);
        var tree = CoverageTree.Build(index);

        Console.WriteLine($"Root      {index.RootPath}");
        Console.WriteLine($"Indexed   {index.Files.Count} files, {index.Sets.Count} sets in {index.Duration.TotalMilliseconds:0} ms");
        Console.WriteLine($"Coverage  {tree.CoveredCount}/{tree.FileCount} files, {Pct(tree.CoveredBytes, tree.Bytes)} of {Size(tree.Bytes)}");
        Console.WriteLine($"Problems  {tree.MissingCount} missing, {tree.ChangedCount} changed, {tree.OverlapCount} overlapping, " +
                          $"{index.Sets.Count(s => s.IsOrphan)} orphan sets, {index.UnreadablePar2Files.Count} unreadable par2 files");
        Console.WriteLine();

        if (showSets)
        {
            Console.WriteLine("Sets");
            foreach (var s in index.Sets)
            {
                Console.WriteLine($"  {s.RecoverySetId.ToShortString()}  {s.Par2Files[0]}");
                Console.WriteLine($"      {s.Strategy}, base '{s.BasePath}', {s.Members.Count} files, {Size(s.DataBytes)}, " +
                                  $"block {Size(s.SliceSize)}, {s.SourceBlocks} source / {s.RecoveryBlocks} recovery blocks, " +
                                  $"{s.Par2Files.Count} par2 files, created ~{s.CreatedUtcApprox:yyyy-MM-dd}, by {s.Creator ?? "?"}");
                if (!s.HasMainPacket) Console.WriteLine("      ! no main packet");
                if (s.DamagedPackets > 0) Console.WriteLine($"      ! {s.DamagedPackets} damaged packets");
                if (s.UndescribedFiles > 0) Console.WriteLine($"      ! {s.UndescribedFiles} files without description");
                foreach (var m in s.Members.Where(m => m.Status != MemberStatus.Covered || m.NameDecodedWithFallback))
                    Console.WriteLine($"      - {m.Name}: {m.Status}{(m.NameDecodedWithFallback ? ", name not UTF-8" : "")}");
            }
            foreach (var u in index.UnreadablePar2Files) Console.WriteLine($"  unreadable: {u}");
            Console.WriteLine();
        }

        Console.WriteLine("Tree");
        Print(tree, 1, showFiles);
        return tree.MissingCount + tree.ChangedCount > 0 ? 1 : 0;
    }

    private static void Print(FolderNode node, int depth, bool showFiles)
    {
        string pad = new(' ', depth * 2);
        Console.WriteLine($"{pad}{node.Name + "/",-28} {Tag(node.State),-12} {node.CoveredCount,5}/{node.FileCount,-5} " +
                          $"{Pct(node.CoveredBytes, node.Bytes),6}  sets {node.SetCount,-4} " +
                          $"{(node.OldestSetCreatedUtc is { } d ? "oldest ~" + d.ToString("yyyy-MM-dd") : "")}");
        foreach (var child in node.Folders.Values) Print(child, depth + 1, showFiles);
        if (!showFiles) return;
        foreach (var f in node.Files)
        {
            string sets = f.MissingFrom is { } m ? "named by " + m.RecoverySetId.ToShortString()
                : string.Join(", ", f.Sets.Select(s => $"{s.RecoverySetId.ToShortString()} {s.Strategy}"));
            Console.WriteLine($"{pad}  {RootIndexerName(f.RelPath),-28} {Tag(f.State),-12} {Size(f.Size),10}  {sets}");
        }
    }

    private static string RootIndexerName(string rel) => rel[(rel.LastIndexOf('/') + 1)..];

    private static string Tag(NodeState s) => s switch
    {
        NodeState.Ok => "ok",
        NodeState.Excluded => "excluded",
        NodeState.NotCovered => "not covered",
        NodeState.Changed => "CHANGED",
        NodeState.Missing => "MISSING",
        _ => s.ToString(),
    };

    private static string Pct(long part, long whole) => whole == 0 ? "-" : $"{100.0 * part / whole:0.0}%";

    private static string Size(long b) => b switch
    {
        < 1024 => $"{b} B",
        < 1024 * 1024 => $"{b / 1024.0:0.#} KB",
        < 1024L * 1024 * 1024 => $"{b / 1048576.0:0.#} MB",
        _ => $"{b / 1073741824.0:0.##} GB",
    };
}

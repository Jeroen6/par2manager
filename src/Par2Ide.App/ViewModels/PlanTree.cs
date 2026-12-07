using System.Collections.ObjectModel;
using Avalonia.Media;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Par2Ide.Core.Catalog;
using Par2Ide.Core.Indexing;
using Par2Ide.Core.Planning;

namespace Par2Ide.App.ViewModels;

/// <summary>Which part of a set's } bracket a row draws.</summary>
public enum BracketPart { None, Line, Single, Top, Middle, Bottom }

/// <summary>One row of the plan tree: a folder or a file, with its part of the bracket and, on one row per set,
/// the par2 file it ends in.</summary>
public sealed partial class PlanTreeRow : ObservableObject
{
    public required int Depth { get; init; }
    public required bool IsFolder { get; init; }
    public required string Name { get; init; }
    public string Size { get; init; } = "";
    /// <summary>"· 23 files" on a collapsed folder.</summary>
    public string Note { get; init; } = "";
    /// <summary>The size label of an exception ("≥ 16 GB", "< 500 MB").</summary>
    public string Tag { get; init; } = "";
    public IBrush? Dot { get; init; }

    public BracketPart Bracket { get; init; }
    public IBrush? SetBrush { get; init; }

    /// <summary>This row carries the set's label (the middle row of its bracket).</summary>
    public bool IsLabel { get; init; }
    public string SetName { get; init; } = "";
    public string SetFiles { get; init; } = "";
    public string SetParity { get; init; } = "";
    public IBrush? SetTint { get; init; }

    /// <summary>Per file mode, on folders: "12 sets" for everything below, with its parity.</summary>
    public string Summary { get; init; } = "";
    public string SummaryParity { get; init; } = "";
    public bool HasSummary => Summary.Length > 0;

    public bool CanExpand { get; init; }
    public bool IsExpanded { get; init; }
    public string Glyph => !CanExpand ? "" : IsExpanded ? "▾" : "▸";
    public double Indent => Depth * 22;
    public bool HasTag => Tag.Length > 0;

    public Action? OnToggle { get; init; }

    [RelayCommand]
    private void Toggle() => OnToggle?.Invoke();
}

/// <summary>
/// Lays a plan out as a file tree (doc/ui.md, Create parity): folders and files in name order, a folder's own files
/// before its subfolders and grouped by set, so every set's bracket covers adjacent rows (a set never spans folders).
/// Folders with many files start collapsed.
/// </summary>
public static class PlanTreeBuilder
{
    public const int CollapseAbove = 20;

    private static readonly IBrush Neutral = new SolidColorBrush(Color.Parse("#8A929C"));

    public static readonly IBrush[] Palette =
        new[] { "#1565C0", "#2E7D32", "#C62828", "#8A5300", "#6A1B9A", "#00838F", "#AD1457", "#4E5B31", "#5D4037", "#283593" }
            .Select(c => (IBrush)new SolidColorBrush(Color.Parse(c))).ToArray();

    public static void Build(ObservableCollection<PlanTreeRow> rows, CreatePlan plan, PlanOptions options, RootConfig config,
        HashSet<string> toggled, Action<string> toggle)
    {
        rows.Clear();
        var setOf = new Dictionary<string, (PlannedSet Set, int Index)>(StringComparer.Ordinal);
        for (int i = 0; i < plan.Sets.Count; i++)
            foreach (var f in plan.Sets[i].Files) setOf[f.RelPath] = (plan.Sets[i], i);

        // Folder tree of the planned files, ancestors included.
        var own = new Dictionary<string, List<FsFile>>(StringComparer.Ordinal);
        var subs = new Dictionary<string, SortedSet<string>>(StringComparer.Ordinal);
        foreach (var f in plan.Sets.SelectMany(s => s.Files))
        {
            var dir = RootIndexer.DirName(f.RelPath);
            (own.TryGetValue(dir, out var l) ? l : own[dir] = []).Add(f);
            for (var d = dir; d.Length > 0; d = RootIndexer.DirName(d))
            {
                var parent = RootIndexer.DirName(d);
                (subs.TryGetValue(parent, out var s) ? s : subs[parent] = new SortedSet<string>(StringComparer.OrdinalIgnoreCase)).Add(d);
            }
        }

        // Per file mode: a folder row sums up the sets below it instead of a stroke per file.
        bool perFile = options.Mode == PlanMode.PerFile;
        var below = new Dictionary<string, HashSet<int>>(StringComparer.Ordinal);
        foreach (var (path, (_, index)) in setOf)
            for (var d = RootIndexer.DirName(path); d.Length > 0; d = RootIndexer.DirName(d))
                (below.TryGetValue(d, out var b) ? b : below[d] = []).Add(index);
        (string Summary, string Parity) Sum(string dir)
        {
            if (!perFile || !below.TryGetValue(dir, out var b)) return ("", "");
            return (b.Count == 1 ? "1 set" : $"{b.Count:N0} sets", NodeViewModel.Bytes(b.Sum(i => plan.Sets[i].ParityBytes)));
        }

        string Tag(FsFile f, PlannedSet set) =>
            options.Mode == PlanMode.PerFolder && options.ExceptLargeFiles && set.Strategy == PlannedStrategy.PerFile
            && f.Size >= config.LargeFileBytes ? $"≥ {NodeViewModel.Bytes(config.LargeFileBytes)}" : "";

        string FolderTag(string dir)
        {
            if (!own.TryGetValue(dir, out var files)) return "";
            long bytes = files.Sum(f => f.Size);
            if (options.Mode == PlanMode.PerFolder && options.ExceptLargeFolders && bytes >= config.LargeFolderBytes)
                return $"≥ {NodeViewModel.Bytes(config.LargeFolderBytes)}";
            if (options.Mode == PlanMode.PerFile && options.SmallFoldersTogether && files.Count > 1 && bytes < config.SmallFolderBytes)
                return $"< {NodeViewModel.Bytes(config.SmallFolderBytes)}";
            return "";
        }

        void Emit(string dir, int depth)
        {
            if (own.TryGetValue(dir, out var files))
            {
                // Grouped by set: per-file sets first (the exceptions), then the folder's set(s).
                var groups = files.GroupBy(f => setOf[f.RelPath].Index)
                    .OrderBy(g => setOf[g.First().RelPath].Set.Strategy == PlannedStrategy.PerFile ? 0 : 1)
                    .ThenBy(g => g.Min(f => f.RelPath), StringComparer.Ordinal);
                foreach (var g in groups)
                {
                    var list = g.OrderBy(f => f.RelPath, StringComparer.Ordinal).ToList();
                    var (set, index) = setOf[list[0].RelPath];
                    for (int r = 0; r < list.Count; r++)
                    {
                        var f = list[r];
                        rows.Add(perFile && set.Strategy == PlannedStrategy.PerFile
                            ? new PlanTreeRow { Depth = depth, IsFolder = false, Name = RootIndexer.FileName(f.RelPath),
                                Size = NodeViewModel.Bytes(f.Size), Tag = Tag(f, set), Dot = Neutral }
                            : Row(depth, false, RootIndexer.FileName(f.RelPath), NodeViewModel.Bytes(f.Size), Tag(f, set),
                                set, index, list.Count, r, ""));
                    }
                }
            }
            if (!subs.TryGetValue(dir, out var children)) return;
            foreach (var sub in children)
            {
                int fileCount = own.TryGetValue(sub, out var subFiles) ? subFiles.Count : 0;
                bool collapsedByDefault = fileCount > CollapseAbove;
                // "toggled" holds the folders the user switched away from their default state.
                bool expanded = collapsedByDefault ? toggled.Contains(sub) : !toggled.Contains(sub);
                var name = RootIndexer.FileName(sub);
                var (summary, summaryParity) = Sum(sub);
                if (expanded || fileCount == 0)
                {
                    rows.Add(new PlanTreeRow
                    {
                        Depth = depth, IsFolder = true, Name = name, Tag = FolderTag(sub), Summary = summary, SummaryParity = summaryParity,
                        CanExpand = true, IsExpanded = true, OnToggle = () => toggle(sub),
                    });
                    Emit(sub, depth + 1);
                    continue;
                }
                // Collapsed: one row for the folder's own files; a bracket when they make one set.
                var sets = subFiles!.Select(f => setOf[f.RelPath]).DistinctBy(s => s.Index).ToList();
                long bytes = subFiles!.Sum(f => f.Size);
                var note = fileCount == 1 ? "· 1 file" : sets.Count == 1 || perFile ? $"· {fileCount:N0} files" : $"· {fileCount:N0} files in {sets.Count:N0} sets";
                bool oneBracket = sets.Count == 1 && !(perFile && sets[0].Set.Strategy == PlannedStrategy.PerFile);
                rows.Add(oneBracket
                    ? Row(depth, true, name, NodeViewModel.Bytes(bytes), FolderTag(sub), sets[0].Set, sets[0].Index, 1, 0, note,
                        canExpand: true, onToggle: () => toggle(sub))
                    : new PlanTreeRow
                    {
                        Depth = depth, IsFolder = true, Name = name, Size = NodeViewModel.Bytes(bytes), Note = note, Tag = FolderTag(sub),
                        Summary = summary, SummaryParity = summaryParity,
                        CanExpand = true, IsExpanded = false, OnToggle = () => toggle(sub),
                    });
            }
        }

        Emit("", 0);
    }

    private static PlanTreeRow Row(int depth, bool isFolder, string name, string size, string tag, PlannedSet set, int index,
        int count, int r, string note, bool canExpand = false, Action? onToggle = null)
    {
        var brush = Palette[index % Palette.Length];
        var part = set.Strategy == PlannedStrategy.PerFile && !isFolder ? BracketPart.Line
            : count == 1 ? BracketPart.Single
            : r == 0 ? BracketPart.Top
            : r == count - 1 ? BracketPart.Bottom
            : BracketPart.Middle;
        bool label = r == (count - 1) / 2;
        return new PlanTreeRow
        {
            Depth = depth, IsFolder = isFolder, Name = name, Size = size, Tag = tag, Note = note,
            Dot = isFolder ? null : brush, Bracket = part, SetBrush = brush, IsLabel = label,
            SetName = label ? RootIndexer.FileName(set.Par2Path) : "",
            SetFiles = !label ? "" : set.Strategy == PlannedStrategy.PerFile ? "a set per file" : set.Files.Count == 1 ? "1 file" : $"{set.Files.Count:N0} files",
            SetParity = label ? NodeViewModel.Bytes(set.ParityBytes) : "",
            SetTint = label ? new SolidColorBrush(((ISolidColorBrush)brush).Color, 0.09) : null,
            CanExpand = canExpand, IsExpanded = false, OnToggle = onToggle,
        };
    }
}

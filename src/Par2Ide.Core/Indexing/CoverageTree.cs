namespace Par2Ide.Core.Indexing;

public enum NodeState
{
    Ok,
    Excluded,
    NotCovered,
    Changed,
    Missing,
}

/// <summary>A folder in the coverage tree with totals rolled up from everything below it.</summary>
public sealed class FolderNode
{
    public required string RelPath { get; init; }
    public string Name => RelPath.Length == 0 ? "." : RootIndexer.FileName(RelPath);
    public SortedDictionary<string, FolderNode> Folders { get; } = new(StringComparer.OrdinalIgnoreCase);
    public List<FileNode> Files { get; } = [];

    public int FileCount { get; internal set; }
    public int CoveredCount { get; internal set; }
    public long Bytes { get; internal set; }
    public long CoveredBytes { get; internal set; }
    public int ChangedCount { get; internal set; }
    public int MissingCount { get; internal set; }
    public int OverlapCount { get; internal set; }

    /// <summary>Sets whose index .par2 file lies in this folder or below.</summary>
    public int SetCount { get; internal set; }
    public DateTime? OldestSetCreatedUtc { get; internal set; }

    public NodeState State =>
        MissingCount > 0 ? NodeState.Missing
        : ChangedCount > 0 ? NodeState.Changed
        : CoveredCount < FileCount ? NodeState.NotCovered
        : NodeState.Ok;
}

public sealed record FileNode(
    string RelPath,
    long Size,
    NodeState State,
    IReadOnlyList<ParSet> Sets,
    /// <summary>For missing files: the set that names them.</summary>
    ParSet? MissingFrom = null);

public static class CoverageTree
{
    public static FolderNode Build(RootIndex index)
    {
        var root = new FolderNode { RelPath = "" };

        foreach (var f in index.Files.Values)
        {
            var sets = index.Coverage.TryGetValue(f.RelPath, out var s) ? s : [];
            NodeState state;
            if (index.Excluded.Contains(f.RelPath)) state = NodeState.Excluded;
            else if (sets.Count == 0) state = NodeState.NotCovered;
            else if (sets.Any(set => set.Members.Any(m =>
                         m.ResolvedRelPath == f.RelPath && m.Status is MemberStatus.SizeMismatch or MemberStatus.ModifiedAfterSet)))
                state = NodeState.Changed;
            else state = NodeState.Ok;

            Folder(root, RootIndexer.DirName(f.RelPath)).Files.Add(new FileNode(f.RelPath, f.Size, state, sets));
        }

        // Files that a set names but that are not on disk appear where they should have been.
        foreach (var set in index.Sets)
        {
            foreach (var m in set.Members.Where(m => m.Status == MemberStatus.Missing))
            {
                var rel = RootIndexer.Resolve(set.BasePath, m.Name) ?? m.Name;
                Folder(root, RootIndexer.DirName(rel)).Files.Add(new FileNode(rel, m.Length, NodeState.Missing, [], set));
            }
            Folder(root, RootIndexer.DirName(set.Par2Files[0])); // make sure the set's folder exists
        }

        Roll(root, index);
        return root;
    }

    private static void Roll(FolderNode node, RootIndex index)
    {
        node.Files.Sort((a, b) => string.Compare(a.RelPath, b.RelPath, StringComparison.OrdinalIgnoreCase));
        var setsHere = index.Sets.Where(s => RootIndexer.DirName(s.Par2Files[0]) == node.RelPath).ToList();
        int setCount = setsHere.Count;
        DateTime? oldest = setsHere.Count > 0 ? setsHere.Min(s => s.CreatedUtcApprox) : null;

        foreach (var f in node.Files)
        {
            switch (f.State)
            {
                case NodeState.Excluded:
                    continue;
                case NodeState.Missing:
                    node.MissingCount++;
                    continue;
            }
            node.FileCount++;
            node.Bytes += f.Size;
            if (f.Sets.Count > 0) { node.CoveredCount++; node.CoveredBytes += f.Size; }
            if (f.Sets.Count > 1) node.OverlapCount++;
            if (f.State == NodeState.Changed) node.ChangedCount++;
        }

        foreach (var child in node.Folders.Values)
        {
            Roll(child, index);
            node.FileCount += child.FileCount;
            node.CoveredCount += child.CoveredCount;
            node.Bytes += child.Bytes;
            node.CoveredBytes += child.CoveredBytes;
            node.ChangedCount += child.ChangedCount;
            node.MissingCount += child.MissingCount;
            node.OverlapCount += child.OverlapCount;
            setCount += child.SetCount;
            if (child.OldestSetCreatedUtc is { } c && (oldest is null || c < oldest)) oldest = c;
        }
        node.SetCount = setCount;
        node.OldestSetCreatedUtc = oldest;
    }

    private static FolderNode Folder(FolderNode root, string rel)
    {
        if (rel.Length == 0) return root;
        var node = root;
        string path = "";
        foreach (var seg in rel.Split('/'))
        {
            path = path.Length == 0 ? seg : path + "/" + seg;
            if (!node.Folders.TryGetValue(seg, out var next))
                node.Folders[seg] = next = new FolderNode { RelPath = path };
            node = next;
        }
        return node;
    }
}

using Par2Manager.Core.Catalog;
using Par2Manager.Core.Par2;

namespace Par2Manager.Core.Indexing;

/// <summary>
/// Health shown as the tree icon; one meaning per value (doc/ui.md). Order is severity: a folder shows the worst
/// state of its contents.
/// </summary>
public enum Health
{
    /// <summary>Verified OK within the interval.</summary>
    Intact = 0,
    /// <summary>Covered by parity, never verified here.</summary>
    Unverified = 1,
    /// <summary>Last OK verify is older than the interval.</summary>
    Overdue = 2,
    /// <summary>Size or modification time changed since its parity was made (edit or damage: verify tells).</summary>
    Changed = 3,
    /// <summary>No parity covers it.</summary>
    NoParity = 4,
    /// <summary>A set names it, but it is not on disk.</summary>
    Gone = 5,
    /// <summary>The last verify found bad blocks in it.</summary>
    Damaged = 6,
}

/// <summary>Inputs for health: verify history and how old a verify may be.</summary>
public sealed record HealthContext(
    IReadOnlyDictionary<Par2Id, VerifyRecord> LatestVerifies,
    DateTime NowUtc,
    TimeSpan VerifyInterval)
{
    public static HealthContext NeverVerified(DateTime nowUtc) =>
        new(new Dictionary<Par2Id, VerifyRecord>(), nowUtc, TimeSpan.FromDays(90));
}

/// <summary>A folder in the coverage tree with totals rolled up from everything below it.</summary>
public sealed class FolderNode
{
    public required string RelPath { get; init; }
    public string Name => RelPath.Length == 0 ? "." : RootIndexer.FileName(RelPath);
    public SortedDictionary<string, FolderNode> Folders { get; } = new(StringComparer.OrdinalIgnoreCase);
    public List<FileNode> Files { get; } = [];

    public Health Health { get; internal set; }

    public int FileCount { get; internal set; }
    public int CoveredCount { get; internal set; }
    public long Bytes { get; internal set; }
    public long CoveredBytes { get; internal set; }
    public int ChangedCount { get; internal set; }
    /// <summary>Files a set names that are gone from disk.</summary>
    public int MissingCount { get; internal set; }
    public int DamagedCount { get; internal set; }
    public int OverlapCount { get; internal set; }
    public int NeverVerifiedCount { get; internal set; }
    public int OverdueCount { get; internal set; }
    /// <summary>Files on disk under another name than their set knows them by (confirmed renames).</summary>
    public int RenamedCount { get; internal set; }
    public int NoParityCount => FileCount - CoveredCount;

    /// <summary>A set stored directly in this folder covers a file under another name.</summary>
    public bool HasRenamedSet { get; internal set; }

    /// <summary>Sets whose index .par2 file lies in this folder or below.</summary>
    public int SetCount { get; internal set; }

    /// <summary>Creation date of the oldest set covering any file at or below this folder.</summary>
    public DateTime? OldestSetCreatedUtc { get; internal set; }

    /// <summary>False for folders that hold no data files at all (for example only .par2 files).</summary>
    public bool HasData => FileCount > 0 || MissingCount > 0;

    /// <summary>Oldest last-verify among covered files below; null when none was ever verified.</summary>
    public DateTime? OldestVerifiedUtc { get; internal set; }
}

public sealed record FileNode(
    string RelPath,
    long Size,
    Health Health,
    bool Excluded,
    IReadOnlyList<ParSet> Sets,
    DateTime? LastVerifiedUtc,
    /// <summary>For files gone from disk: the set that names them.</summary>
    ParSet? MissingFrom = null,
    /// <summary>The name a set knows the file by, when par2 confirmed it under this one (a rename).</summary>
    string? RenamedFrom = null)
{
    public bool OnDisk => MissingFrom is null;
}

public static class CoverageTree
{
    public static FolderNode Build(RootIndex index, HealthContext? health = null)
    {
        health ??= HealthContext.NeverVerified(DateTime.UtcNow);
        var root = new FolderNode { RelPath = "" };

        foreach (var f in index.Files.Values)
        {
            var sets = index.Coverage.TryGetValue(f.RelPath, out var s) ? s : [];
            Folder(root, RootIndexer.DirName(f.RelPath)).Files.Add(Evaluate(f, sets, index, health));
        }

        // Files that a set names but that are not on disk appear where they should have been.
        foreach (var set in index.Sets)
        {
            foreach (var m in set.Members.Where(m => m.Status == MemberStatus.Missing))
            {
                var rel = RootIndexer.Resolve(set.BasePath, m.Name) ?? m.Name;
                var verified = health.LatestVerifies.TryGetValue(set.RecoverySetId, out var v) ? v.FinishedUtc : (DateTime?)null;
                Folder(root, RootIndexer.DirName(rel)).Files.Add(
                    new FileNode(rel, m.Length, Health.Gone, false, [], verified, set));
            }
            Folder(root, RootIndexer.DirName(set.Par2Files[0])); // make sure the set's folder exists
        }

        Roll(root, index);
        return root;
    }

    private static FileNode Evaluate(FsFile f, IReadOnlyList<ParSet> sets, RootIndex index, HealthContext ctx)
    {
        if (index.Excluded.Contains(f.RelPath))
            return new FileNode(f.RelPath, f.Size, Health.Intact, true, sets, null);
        if (sets.Count == 0)
            return new FileNode(f.RelPath, f.Size, Health.NoParity, false, sets, null);

        // With overlapping sets the best-maintained set counts: one sound set is enough protection.
        Health best = Health.Damaged;
        DateTime? bestVerified = null;
        bool first = true;
        string? renamedFrom = null;
        foreach (var set in sets)
        {
            var member = set.Members.First(m => m.ResolvedRelPath == f.RelPath);
            renamedFrom ??= member.RenamedFrom;
            ctx.LatestVerifies.TryGetValue(set.RecoverySetId, out var v);
            Health h;
            if (v is not null && v.Outcome != VerifyOutcome.Ok && v.DamagedFiles.Contains(f.RelPath)) h = Health.Damaged;
            else if (member.Status == MemberStatus.SizeMismatch
                     || (member.Status == MemberStatus.ModifiedAfterSet && !VerifiedSince(v, f.LastWriteUtc)))
                h = Health.Changed;
            else if (v is null) h = Health.Unverified;
            else if (ctx.NowUtc - v.FinishedUtc > ctx.VerifyInterval) h = Health.Overdue;
            else h = Health.Intact;

            // Start from "damaged, never verified": the first set always counts, then better health, then a newer verify.
            if (first || h < best || (h == best && v is not null && (bestVerified is null || v.FinishedUtc > bestVerified)))
            {
                best = h;
                bestVerified = v?.FinishedUtc;
            }
            first = false;
        }
        return new FileNode(f.RelPath, f.Size, best, false, sets, bestVerified, RenamedFrom: renamedFrom);
    }

    /// <summary>
    /// A file whose modification time is newer than its set but whose content an OK verify checked afterwards
    /// (for example after a repair) is not changed.
    /// </summary>
    private static bool VerifiedSince(VerifyRecord? v, DateTime lastWriteUtc) =>
        v is { Outcome: VerifyOutcome.Ok } && v.FinishedUtc >= lastWriteUtc;

    private static void Roll(FolderNode node, RootIndex index)
    {
        node.Files.Sort((a, b) => string.Compare(a.RelPath, b.RelPath, StringComparison.OrdinalIgnoreCase));
        var setsHere = index.Sets.Where(s => RootIndexer.DirName(s.Par2Files[0]) == node.RelPath).ToList();
        int setCount = setsHere.Count;
        DateTime? oldestCreated = null;
        DateTime? oldestVerified = null;
        Health health = Health.Intact;

        foreach (var f in node.Files)
        {
            if (f.Excluded) continue;
            if (f.Health > health) health = f.Health;
            foreach (var set in f.Sets) oldestCreated = Min(oldestCreated, set.CreatedUtcApprox);
            if (f.MissingFrom is { } from) oldestCreated = Min(oldestCreated, from.CreatedUtcApprox);
            if (!f.OnDisk) { node.MissingCount++; continue; }

            node.FileCount++;
            node.Bytes += f.Size;
            if (f.Sets.Count > 0)
            {
                node.CoveredCount++;
                node.CoveredBytes += f.Size;
                if (f.LastVerifiedUtc is { } lv) oldestVerified = Min(oldestVerified, lv);
                else node.NeverVerifiedCount++;
            }
            if (f.Sets.Count > 1) node.OverlapCount++;
            if (f.Health == Health.Changed) node.ChangedCount++;
            if (f.Health == Health.Damaged) node.DamagedCount++;
            if (f.Health == Health.Overdue) node.OverdueCount++;
            if (f.RenamedFrom is not null) node.RenamedCount++;
        }
        node.HasRenamedSet = setsHere.Any(s => s.Members.Any(m => m.RenamedFrom is not null));

        foreach (var child in node.Folders.Values)
        {
            Roll(child, index);
            if (child.HasData && child.Health > health) health = child.Health;
            node.FileCount += child.FileCount;
            node.CoveredCount += child.CoveredCount;
            node.Bytes += child.Bytes;
            node.CoveredBytes += child.CoveredBytes;
            node.ChangedCount += child.ChangedCount;
            node.MissingCount += child.MissingCount;
            node.DamagedCount += child.DamagedCount;
            node.OverlapCount += child.OverlapCount;
            node.NeverVerifiedCount += child.NeverVerifiedCount;
            node.OverdueCount += child.OverdueCount;
            node.RenamedCount += child.RenamedCount;
            setCount += child.SetCount;
            if (child.OldestSetCreatedUtc is { } c) oldestCreated = Min(oldestCreated, c);
            if (child.OldestVerifiedUtc is { } v) oldestVerified = Min(oldestVerified, v);
        }
        node.Health = health;
        node.SetCount = setCount;
        node.OldestSetCreatedUtc = oldestCreated;
        node.OldestVerifiedUtc = oldestVerified;
    }

    private static DateTime Min(DateTime? a, DateTime b) => a is { } x && x < b ? x : b;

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

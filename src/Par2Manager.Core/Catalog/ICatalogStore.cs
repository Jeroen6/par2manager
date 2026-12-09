using Par2Manager.Core.Indexing;
using Par2Manager.Core.Par2;

namespace Par2Manager.Core.Catalog;

/// <summary>Result of one verify run of one set.</summary>
public sealed record VerifyRecord(
    Par2Id SetId,
    DateTime StartedUtc,
    DateTime FinishedUtc,
    VerifyOutcome Outcome,
    int DamagedBlocks,
    int RecoveryBlocksAvailable,
    /// <summary>Damaged or missing files, relative to the root.</summary>
    IReadOnlyList<string> DamagedFiles,
    VerifyKind Kind = VerifyKind.Full);

/// <summary>How a set was checked.</summary>
public enum VerifyKind
{
    /// <summary>par2 verify: the data files against the par2 files.</summary>
    Full,

    /// <summary>A create succeeded and its par2 files read back intact: the data matched the parity when it was
    /// made, but the data was not read again.</summary>
    AtCreation,
}

/// <summary>
/// The catalog in <c>.par2manager/catalog.db</c>. Everything except verify history can be rebuilt
/// from the par2 files; verify history can be rebuilt from <c>events.jsonl</c>.
/// Implementations are thread-safe: parallel verifies record into the same store.
/// </summary>
public interface ICatalogStore : IDisposable
{
    /// <summary>Replaces sets, covered files and scanned files with a fresh index.</summary>
    void SaveIndex(RootIndex index, DateTime utc);

    DateTime? LastIndexedUtc { get; }

    void RecordVerify(VerifyRecord record);

    /// <summary>Most recent verify per set.</summary>
    IReadOnlyDictionary<Par2Id, VerifyRecord> LatestVerifies();

    IReadOnlyList<VerifyRecord> VerifyHistory(Par2Id setId);

    /// <summary>Renames par2 confirmed (doc/spec.md, Renamed files). Rebuildable: the next verify confirms them again.</summary>
    IReadOnlyList<ConfirmedRename> Renames();

    /// <summary>Replaces every stored rename with <paramref name="renames"/>.</summary>
    void ReplaceRenames(IReadOnlyList<ConfirmedRename> renames);

    /// <summary>Copies the database to <paramref name="path"/> (used for catalog.db.bak).</summary>
    void BackupTo(string path);
}

public static class CatalogEvents
{
    public static CatalogEvent ToEvent(VerifyRecord r, string? par2File) => new()
    {
        Utc = r.FinishedUtc,
        Type = CatalogEventType.Verified,
        SetId = r.SetId.ToString(),
        Par2File = par2File,
        Outcome = r.Outcome,
        DamagedBlocks = r.DamagedBlocks,
        RecoveryBlocksAvailable = r.RecoveryBlocksAvailable,
        Detail = r.DamagedFiles.Count == 0 ? null : string.Join('\n', r.DamagedFiles),
        Kind = r.Kind == VerifyKind.Full ? null : r.Kind, // absent = full, as in logs written before kinds existed
    };

    /// <summary>Verify records reconstructed from the log, oldest first.</summary>
    public static IEnumerable<VerifyRecord> ToVerifyRecords(IEnumerable<CatalogEvent> events)
    {
        foreach (var e in events.Where(e => e.Type == CatalogEventType.Verified).OrderBy(e => e.Utc))
        {
            if (e.SetId is null || e.Outcome is null || e.SetId.Length != 32) continue;
            byte[] bytes;
            try { bytes = Convert.FromHexString(e.SetId); }
            catch (FormatException) { continue; }
            yield return new VerifyRecord(
                Par2Id.FromBytes(bytes), e.Utc, e.Utc, e.Outcome.Value,
                e.DamagedBlocks ?? 0, e.RecoveryBlocksAvailable ?? 0,
                e.Detail?.Split('\n', StringSplitOptions.RemoveEmptyEntries) ?? [],
                e.Kind ?? VerifyKind.Full);
        }
    }
}

/// <summary>Catalog kept in memory: for tests, and as the fallback when no database can be opened.</summary>
public sealed class InMemoryCatalogStore : ICatalogStore
{
    private readonly List<VerifyRecord> _verifies = [];
    private readonly Lock _gate = new();

    public RootIndex? Index { get; private set; }
    public DateTime? LastIndexedUtc { get; private set; }

    public void SaveIndex(RootIndex index, DateTime utc) { lock (_gate) { Index = index; LastIndexedUtc = utc; } }

    public void RecordVerify(VerifyRecord record) { lock (_gate) _verifies.Add(record); }

    public IReadOnlyDictionary<Par2Id, VerifyRecord> LatestVerifies()
    {
        lock (_gate) return _verifies.GroupBy(v => v.SetId).ToDictionary(g => g.Key, g => g.MaxBy(v => v.FinishedUtc)!);
    }

    public IReadOnlyList<VerifyRecord> VerifyHistory(Par2Id setId)
    {
        lock (_gate) return _verifies.Where(v => v.SetId == setId).OrderBy(v => v.FinishedUtc).ToList();
    }

    private IReadOnlyList<ConfirmedRename> _renames = [];

    public IReadOnlyList<ConfirmedRename> Renames() { lock (_gate) return _renames; }

    public void ReplaceRenames(IReadOnlyList<ConfirmedRename> renames) { lock (_gate) _renames = [.. renames]; }

    public void BackupTo(string path) { }

    public void Dispose() { }
}

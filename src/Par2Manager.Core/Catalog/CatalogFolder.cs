using System.Security.Cryptography;
using System.Text;
using Par2Manager.Core.Engine;
using Par2Manager.Core.Indexing;
using Par2Manager.Core.Par2;

namespace Par2Manager.Core.Catalog;

public enum CatalogOpenState
{
    /// <summary>Existing catalog passed its integrity check.</summary>
    Opened,
    /// <summary>No catalog yet; a new one was created.</summary>
    Created,
    /// <summary>Catalog was damaged; the backup was restored and newer log events replayed.</summary>
    RestoredFromBackup,
    /// <summary>Catalog and backup were unusable; verify history was rebuilt from events.jsonl.</summary>
    RebuiltFromLog,
}

/// <summary>
/// The <c>.par2manager</c> folder of a root: root.json, catalog.db (+ .bak) and events.jsonl.
/// Falls back to the user's app-data folder when the root cannot be written.
/// </summary>
public sealed class CatalogFolder : IDisposable
{
    public const string FolderName = ".par2manager";

    public string RootPath { get; }
    public string Directory { get; }
    public bool IsFallbackLocation { get; }
    public RootConfig Config { get; private set; }
    public ICatalogStore Store { get; }
    public EventLog Log { get; }
    public CatalogOpenState OpenState { get; }
    public int CorruptLogLines { get; }

    public string ConfigPath => Path.Combine(Directory, "root.json");
    public string DatabasePath => Path.Combine(Directory, "catalog.db");
    public string BackupPath => DatabasePath + ".bak";

    private bool _healthy;

    /// <summary>Held while the root is open: no other instance or computer works in it meanwhile.</summary>
    private readonly RootLock? _lock;

    /// <summary>Opened with *Open anyway*: this instance does not hold the root's lock.</summary>
    public bool IsUnlocked => _lock is null;

    private CatalogFolder(string root, string dir, bool fallback, RootConfig config, ICatalogStore store,
        EventLog log, CatalogOpenState state, int corruptLines, RootLock? rootLock)
    {
        _lock = rootLock;
        RootPath = root;
        Directory = dir;
        IsFallbackLocation = fallback;
        Config = config;
        Store = store;
        Log = log;
        OpenState = state;
        CorruptLogLines = corruptLines;
        _healthy = true;
    }

    /// <param name="fallbackBase">Where catalogs of read-only roots live; default: local app data/Par2Manager/roots.</param>
    /// <param name="withoutLock">Open even when another instance holds the root (the user chose *Open anyway*, for
    /// a lock that a network share keeps after the computer holding it dropped off). Nothing guards the root then.</param>
    /// <exception cref="RootInUseException">Another instance holds the root and <paramref name="withoutLock"/> is false.</exception>
    public static CatalogFolder Open(string rootPath, ICatalogStoreFactory factory, string? fallbackBase = null,
        bool withoutLock = false)
    {
        rootPath = Path.GetFullPath(rootPath);
        string dir = Path.Combine(rootPath, FolderName);
        bool fallback = false;
        if (!TryPrepare(dir))
        {
            fallbackBase ??= Path.Combine(AppDataFolder.Path, "roots");
            dir = Path.Combine(fallbackBase, Key(rootPath));
            System.IO.Directory.CreateDirectory(dir);
            fallback = true;
        }

        // Taken before anything is read or written; a second instance stops here (RootInUseException).
        RootLock? rootLock;
        try { rootLock = RootLock.Acquire(dir, rootPath); }
        catch (RootInUseException) when (withoutLock) { rootLock = null; }
        try
        {
            var configPath = Path.Combine(dir, "root.json");
            RootConfig config;
            bool hadConfig = File.Exists(configPath);
            config = hadConfig ? RootConfig.Load(configPath) : new RootConfig { Media = MediaDetector.Detect(rootPath) };
            if (config.RootId == Guid.Empty || !hadConfig)
            {
                config = config with { RootId = config.RootId == Guid.Empty ? Guid.NewGuid() : config.RootId };
                config.Save(configPath);
            }

            var log = new EventLog(Path.Combine(dir, "events.jsonl"));
            var logRead = log.ReadAll();
            var db = Path.Combine(dir, "catalog.db");
            var (store, state) = OpenStore(db, config.Media, factory, logRead.Events);
            return new CatalogFolder(rootPath, dir, fallback, config, store, log, state, logRead.CorruptLines, rootLock);
        }
        catch
        {
            rootLock?.Dispose();
            throw;
        }
    }

    private static (ICatalogStore, CatalogOpenState) OpenStore(
        string db, StorageMedia media, ICatalogStoreFactory factory, IReadOnlyList<CatalogEvent> events)
    {
        bool existed = File.Exists(db);
        try
        {
            var s = factory.Open(db, media);
            if (existed) return (s, CatalogOpenState.Opened);
            // A missing database with a log means the database was lost: rebuild history.
            Replay(s, events, after: null);
            return (s, events.Count > 0 ? CatalogOpenState.RebuiltFromLog : CatalogOpenState.Created);
        }
        catch (CatalogCorruptException)
        {
            Quarantine(db);
        }

        var bak = db + ".bak";
        if (File.Exists(bak))
        {
            File.Copy(bak, db, overwrite: true);
            try
            {
                var s = factory.Open(db, media);
                var latest = s.LatestVerifies().Values.Select(v => v.FinishedUtc).DefaultIfEmpty(DateTime.MinValue).Max();
                Replay(s, events, after: latest);
                return (s, CatalogOpenState.RestoredFromBackup);
            }
            catch (CatalogCorruptException)
            {
                Quarantine(db);
            }
        }

        var fresh = factory.Open(db, media);
        Replay(fresh, events, after: null);
        return (fresh, CatalogOpenState.RebuiltFromLog);
    }

    private static void Replay(ICatalogStore store, IEnumerable<CatalogEvent> events, DateTime? after)
    {
        foreach (var r in CatalogEvents.ToVerifyRecords(events))
            if (after is null || r.FinishedUtc > after) store.RecordVerify(r);
    }

    /// <summary>Moves a damaged database (and its journal files) aside, never deleting it.</summary>
    private static void Quarantine(string db)
    {
        var stamp = DateTime.UtcNow.ToString("yyyyMMdd-HHmmss");
        foreach (var suffix in new[] { "", "-wal", "-shm", "-journal" })
            if (File.Exists(db + suffix))
                File.Move(db + suffix, $"{db}.corrupt-{stamp}{suffix}", overwrite: true);
    }

    /// <summary>Indexes the root, saves the result in the catalog and logs it. Stored renames that no longer apply
    /// (the file changed, moved again, or has its own name back) are dropped. A cancelled index saves nothing.</summary>
    public RootIndex Index(CancellationToken ct = default)
    {
        var renames = Store.Renames();
        var index = RootIndexer.Index(RootPath, Options(renames), ct);
        ct.ThrowIfCancellationRequested();
        var applied = index.Sets
            .SelectMany(s => s.Members.Where(m => m.RenamedFrom is not null).Select(m => (s.RecoverySetId, m.FileId)))
            .ToHashSet();
        lock (_renameGate)
        {
            // A verify may have stored renames while the index ran; only those the index saw and could not apply go.
            var current = Store.Renames();
            var keep = current.Where(r => applied.Contains((r.SetId, r.FileId)) || !renames.Contains(r)).ToList();
            if (keep.Count != current.Count) Store.ReplaceRenames(keep);
        }
        var now = DateTime.UtcNow;
        Store.SaveIndex(index, now);
        Log.Append(new CatalogEvent
        {
            Utc = now,
            Type = CatalogEventType.Indexed,
            Detail = $"{index.Files.Count} files, {index.Sets.Count} sets",
        });
        return index;
    }

    /// <summary>Re-reads a few folders after a create or repair (see <see cref="RootIndexer.Refresh"/>) and saves the
    /// result. Not logged: the full index that follows the queue is.</summary>
    public RootIndex Refresh(RootIndex index, IEnumerable<string> folders)
    {
        var refreshed = RootIndexer.Refresh(index, folders, Options(Store.Renames()));
        Store.SaveIndex(refreshed, DateTime.UtcNow);
        return refreshed;
    }

    private IndexOptions Options(IReadOnlyCollection<ConfirmedRename> renames) =>
        new() { ExcludedFileNames = Config.ExcludedNames, Renames = renames };

    /// <summary>Renames of one set are read, changed and written back as a whole; parallel verifies take turns.</summary>
    private readonly Lock _renameGate = new();

    /// <summary>
    /// Stores what a verify of <paramref name="set"/> found about renames: every member par2 matched in one of the
    /// <paramref name="extraFiles"/> ("is a match for"), with the file's size and modification time now. Replaces
    /// what was stored for the set, so a file that no longer matches is forgotten.
    /// </summary>
    public void RecordRenames(ParSet set, Par2RunResult result, IReadOnlyList<string> extraFiles)
    {
        var found = new List<ConfirmedRename>();
        foreach (var m in result.Matches)
        {
            var member = set.Members.FirstOrDefault(x => x.Name == m.TargetName)
                ?? set.Members.FirstOrDefault(x => string.Equals(RootIndexer.Resolve(set.BasePath, x.Name),
                    RootIndexer.Resolve(set.BasePath, m.TargetName), StringComparison.OrdinalIgnoreCase));
            var rel = ExtraFile(set, m.FoundName, extraFiles);
            if (member is null || rel is null) continue;
            var info = new FileInfo(Path.Combine(RootPath, rel.Replace('/', Path.DirectorySeparatorChar)));
            if (!info.Exists || info.Length != member.Length) continue;
            found.Add(new ConfirmedRename(set.RecoverySetId, member.FileId, rel, info.Length, info.LastWriteTimeUtc));
        }
        lock (_renameGate)
        {
            var all = Store.Renames();
            if (found.Count == 0 && all.All(r => r.SetId != set.RecoverySetId)) return;
            Store.ReplaceRenames([.. all.Where(r => r.SetId != set.RecoverySetId), .. found]);
        }
    }

    /// <summary>The set's members all have their own names again (after a repair).</summary>
    public void ForgetRenames(Par2Id setId)
    {
        lock (_renameGate)
        {
            var all = Store.Renames();
            if (all.Any(r => r.SetId == setId)) Store.ReplaceRenames([.. all.Where(r => r.SetId != setId)]);
        }
    }

    /// <summary>Which of the files handed to par2 it means by <paramref name="engineName"/>: the engine prints names
    /// relative to the set's base path.</summary>
    private static string? ExtraFile(ParSet set, string engineName, IReadOnlyList<string> extraFiles)
    {
        var resolved = RootIndexer.Resolve(set.BasePath, engineName);
        return extraFiles.FirstOrDefault(e => string.Equals(e, resolved, StringComparison.OrdinalIgnoreCase))
            ?? extraFiles.SingleOrDefault(e => engineName.EndsWith(RootIndexer.FileName(e), StringComparison.OrdinalIgnoreCase));
    }

    public void RecordVerify(VerifyRecord record, string? par2File)
    {
        Store.RecordVerify(record);
        Log.Append(CatalogEvents.ToEvent(record, par2File));
    }

    public HealthContext HealthContext(DateTime? nowUtc = null) =>
        new(Store.LatestVerifies(), nowUtc ?? DateTime.UtcNow, TimeSpan.FromDays(Config.VerifyIntervalDays));

    public void UpdateConfig(RootConfig config)
    {
        config.Save(ConfigPath);
        Config = config;
    }

    /// <summary>Call when an operation failed so the session does not overwrite the backup.</summary>
    public void MarkUnhealthy() => _healthy = false;

    /// <summary>Refreshes catalog.db.bak after a session in which the catalog was usable.</summary>
    public void Dispose()
    {
        try
        {
            if (_healthy) Store.BackupTo(BackupPath);
        }
        finally
        {
            try { Store.Dispose(); }
            finally { _lock?.Dispose(); } // last: the next instance finds the catalog closed and backed up
        }
    }

    private static bool TryPrepare(string dir)
    {
        try
        {
            var info = System.IO.Directory.CreateDirectory(dir);
            if (OperatingSystem.IsWindows())
                info.Attributes |= FileAttributes.Hidden;
            var probe = Path.Combine(dir, ".write-test");
            File.WriteAllText(probe, "");
            File.Delete(probe);
            return true;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    private static string Key(string rootPath) =>
        Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(rootPath.ToUpperInvariant())))[..16];
}

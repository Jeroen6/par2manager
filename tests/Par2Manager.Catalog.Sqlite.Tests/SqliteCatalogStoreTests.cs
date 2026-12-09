using Microsoft.Data.Sqlite;
using Par2Manager.Catalog.Sqlite;
using Par2Manager.Core.Catalog;
using Par2Manager.Core.Indexing;
using Par2Manager.Core.Par2;

namespace Par2Manager.Catalog.Sqlite.Tests;

[TestClass]
public sealed class SqliteCatalogStoreTests
{
    private string _dir = null!;
    private string Db => Path.Combine(_dir, "catalog.db");

    private static readonly Par2Id SetA = new(new UInt128(1, 2));
    private static readonly Par2Id SetB = new(new UInt128(3, 4));

    [TestInitialize]
    public void Init()
    {
        _dir = Path.Combine(Path.GetTempPath(), "par2manager-sql-" + Guid.NewGuid().ToString("N")[..8]);
        Directory.CreateDirectory(_dir);
    }

    [TestCleanup]
    public void Clean()
    {
        SqliteConnection.ClearAllPools();
        Directory.Delete(_dir, recursive: true);
    }

    private static VerifyRecord V(Par2Id id, DateTime utc, VerifyOutcome o = VerifyOutcome.Ok, params string[] files) =>
        new(id, utc.AddMinutes(-2), utc, o, files.Length, 12, files);

    [TestMethod]
    [DataRow(StorageMedia.Hdd)]
    [DataRow(StorageMedia.Network)]
    public void Verifies_round_trip_and_latest_wins(StorageMedia media)
    {
        var t = new DateTime(2026, 12, 5, 10, 0, 0, DateTimeKind.Utc);
        using (var s = SqliteCatalogStore.Open(Db, media))
        {
            s.RecordVerify(V(SetA, t));
            s.RecordVerify(V(SetA, t.AddDays(1), VerifyOutcome.Damaged, "a/b.jpg", "c d.txt"));
            s.RecordVerify(V(SetB, t));
        }
        using (var s = SqliteCatalogStore.Open(Db, media))
        {
            var latest = s.LatestVerifies();
            Assert.AreEqual(2, latest.Count);
            Assert.AreEqual(VerifyOutcome.Damaged, latest[SetA].Outcome);
            Assert.AreEqual(t.AddDays(1), latest[SetA].FinishedUtc);
            Assert.AreEqual(DateTimeKind.Utc, latest[SetA].FinishedUtc.Kind);
            CollectionAssert.AreEqual(new[] { "a/b.jpg", "c d.txt" }, latest[SetA].DamagedFiles.ToArray());
            Assert.AreEqual(2, s.VerifyHistory(SetA).Count);
            Assert.AreEqual(0, latest[SetB].DamagedFiles.Count);
        }
    }

    [TestMethod]
    public void Save_index_replaces_previous_and_keeps_history()
    {
        var index = new RootIndex
        {
            RootPath = _dir,
            Files = new Dictionary<string, FsFile> { ["a.txt"] = new("a.txt", 10, DateTime.UtcNow), ["b.txt"] = new("b.txt", 20, DateTime.UtcNow) },
            Sets = [new ParSet
            {
                RecoverySetId = SetA,
                Par2Files = ["a.txt.par2", "a.txt.vol0+1.par2"],
                BasePath = "",
                SliceSize = 4096,
                RecoveryBlocks = 1,
                CreatedUtcApprox = DateTime.UtcNow,
                Strategy = SetStrategy.PerFile,
                HasMainPacket = true,
                Members = [new SetMember(new Par2Id(new UInt128(9, 9)), "a.txt", false, 10, "a.txt", MemberStatus.Covered)],
            }],
            Coverage = new Dictionary<string, IReadOnlyList<ParSet>>(),
            UnreadablePar2Files = [],
            Excluded = new HashSet<string>(),
        };
        var when = new DateTime(2026, 12, 5, 0, 0, 0, DateTimeKind.Utc);
        using var s = SqliteCatalogStore.Open(Db, StorageMedia.Ssd);
        s.RecordVerify(V(SetA, when));
        s.SaveIndex(index, when);
        s.SaveIndex(index, when.AddHours(1)); // second save must not hit primary-key conflicts
        Assert.AreEqual(when.AddHours(1), s.LastIndexedUtc);
        Assert.AreEqual(1, s.VerifyHistory(SetA).Count);
    }

    [TestMethod]
    public void Verify_kind_round_trips_and_a_version_1_catalog_is_upgraded()
    {
        var t = new DateTime(2026, 12, 7, 10, 0, 0, DateTimeKind.Utc);
        // A version 1 catalog: no kind column.
        using (var store = SqliteCatalogStore.Open(Db, StorageMedia.Hdd))
            store.RecordVerify(V(SetA, t));
        SqliteConnection.ClearAllPools();
        using (var db = new SqliteConnection($"Data Source={Db};Pooling=False"))
        {
            db.Open();
            using var cmd = db.CreateCommand();
            cmd.CommandText = "ALTER TABLE verify DROP COLUMN kind; UPDATE meta SET value='1' WHERE key='schema_version';";
            cmd.ExecuteNonQuery();
        }

        using (var store = SqliteCatalogStore.Open(Db, StorageMedia.Hdd))
        {
            Assert.AreEqual(VerifyKind.Full, store.LatestVerifies()[SetA].Kind, "old records were full verifies");
            store.RecordVerify(V(SetB, t) with { Kind = VerifyKind.AtCreation });
        }
        using (var store = SqliteCatalogStore.Open(Db, StorageMedia.Hdd))
        {
            Assert.AreEqual(VerifyKind.AtCreation, store.LatestVerifies()[SetB].Kind);
            Assert.AreEqual(VerifyKind.Full, store.LatestVerifies()[SetA].Kind);
        }
    }

    [TestMethod]
    public void Renames_round_trip_and_a_version_2_catalog_is_upgraded()
    {
        var t = new DateTime(2026, 12, 9, 10, 0, 0, DateTimeKind.Utc);
        using (var store = SqliteCatalogStore.Open(Db, StorageMedia.Hdd))
            store.RecordVerify(V(SetA, t));
        SqliteConnection.ClearAllPools();
        using (var db = new SqliteConnection($"Data Source={Db};Pooling=False"))
        {
            db.Open();
            using var cmd = db.CreateCommand();
            cmd.CommandText = "DROP TABLE renamed_file; UPDATE meta SET value='2' WHERE key='schema_version';";
            cmd.ExecuteNonQuery();
        }

        var rename = new ConfirmedRename(SetA, new Par2Id(new UInt128(7, 7)), "show/Show - s01e01 - Pilot.mkv", 30_000, t);
        using (var store = SqliteCatalogStore.Open(Db, StorageMedia.Hdd))
        {
            Assert.AreEqual(0, store.Renames().Count);
            store.ReplaceRenames([rename]);
        }
        using (var store = SqliteCatalogStore.Open(Db, StorageMedia.Hdd))
        {
            var back = store.Renames().Single();
            Assert.AreEqual(rename, back);
            Assert.AreEqual(DateTimeKind.Utc, back.LastWriteUtc.Kind);
            Assert.AreEqual(1, store.VerifyHistory(SetA).Count, "history survives the upgrade");
            store.ReplaceRenames([]);
            Assert.AreEqual(0, store.Renames().Count);
        }
    }

    [TestMethod]
    public void Backup_is_a_readable_copy()
    {
        using (var s = SqliteCatalogStore.Open(Db, StorageMedia.Hdd))
        {
            s.RecordVerify(V(SetA, DateTime.UtcNow));
            s.BackupTo(Db + ".bak");
        }
        using var b = SqliteCatalogStore.Open(Db + ".bak", StorageMedia.Hdd);
        Assert.AreEqual(1, b.VerifyHistory(SetA).Count);
    }

    [TestMethod]
    public void Garbage_file_is_reported_corrupt()
    {
        File.WriteAllBytes(Db, Enumerable.Repeat((byte)0x5A, 8192).ToArray());
        Assert.ThrowsExactly<CatalogCorruptException>(() => SqliteCatalogStore.Open(Db, StorageMedia.Hdd));
    }

    [TestMethod]
    public void Catalog_folder_restores_damaged_catalog_from_backup_and_replays_log()
    {
        var root = Path.Combine(_dir, "root");
        Directory.CreateDirectory(root);
        var factory = new SqliteCatalogStoreFactory();
        var t = new DateTime(2026, 12, 1, 0, 0, 0, DateTimeKind.Utc);

        using (var p = CatalogFolder.Open(root, factory))
            p.RecordVerify(V(SetA, t), "a.par2"); // backup written on dispose
        using (var p = CatalogFolder.Open(root, factory))
        {
            p.RecordVerify(V(SetA, t.AddDays(1)), "a.par2");
            p.MarkUnhealthy(); // keep the older backup: the second verify exists only in db and log
        }
        SqliteConnection.ClearAllPools();

        var db = Path.Combine(root, ".par2manager", "catalog.db");
        foreach (var f in new[] { db + "-wal", db + "-shm" }) if (File.Exists(f)) File.Delete(f);
        using (var fs = File.Open(db, FileMode.Open, FileAccess.Write))
        {
            fs.Position = 0;
            fs.Write(new byte[100]); // wipe the header
        }

        using var q = CatalogFolder.Open(root, factory);
        Assert.AreEqual(CatalogOpenState.RestoredFromBackup, q.OpenState);
        var history = q.Store.VerifyHistory(SetA);
        Assert.AreEqual(2, history.Count); // one from the backup, one replayed from events.jsonl
        Assert.AreEqual(t.AddDays(1), q.Store.LatestVerifies()[SetA].FinishedUtc);
    }
}

using Par2Manager.Core.Catalog;
using Par2Manager.Core.Par2;

namespace Par2Manager.Core.Tests;

[TestClass]
public sealed class CatalogTests
{
    private string _dir = null!;

    [TestInitialize]
    public void Init()
    {
        _dir = Path.Combine(Path.GetTempPath(), "par2manager-cat-" + Guid.NewGuid().ToString("N")[..8]);
        Directory.CreateDirectory(_dir);
    }

    [TestCleanup]
    public void Clean() => Directory.Delete(_dir, recursive: true);

    private static readonly Par2Id SetA = new(new UInt128(0x0102030405060708UL, 0x090a0b0c0d0e0f10UL));

    private static VerifyRecord Verify(DateTime utc, VerifyOutcome outcome = VerifyOutcome.Ok, params string[] damaged) =>
        new(SetA, utc.AddMinutes(-1), utc, outcome, damaged.Length, 10, damaged);

    [TestMethod]
    public void Event_log_round_trips_and_skips_corrupt_lines()
    {
        var log = new EventLog(Path.Combine(_dir, "events.jsonl"));
        var t = new DateTime(2026, 12, 5, 1, 0, 0, DateTimeKind.Utc);
        log.Append(CatalogEvents.ToEvent(Verify(t, VerifyOutcome.Damaged, "a/b.jpg", "c.txt"), "a/set.par2"));
        File.AppendAllText(log.Path, "{\"utc\":\"2026-12-05T01:00:00Z\",\"ty\n");      // torn write
        File.AppendAllText(log.Path, "{\"type\":\"verified\"}\n");                       // missing required utc
        log.Append(new CatalogEvent { Utc = t, Type = CatalogEventType.Indexed, Detail = "x" });

        var read = log.ReadAll();
        Assert.AreEqual(2, read.CorruptLines);
        Assert.AreEqual(2, read.Events.Count);

        var r = CatalogEvents.ToVerifyRecords(read.Events).Single();
        Assert.AreEqual(SetA, r.SetId);
        Assert.AreEqual(VerifyOutcome.Damaged, r.Outcome);
        CollectionAssert.AreEquivalent(new[] { "a/b.jpg", "c.txt" }, r.DamagedFiles.ToArray());
        Assert.AreEqual(t, r.FinishedUtc);
    }

    [TestMethod]
    public void Root_config_round_trips()
    {
        var path = Path.Combine(_dir, "root.json");
        var c = new RootConfig { RootId = Guid.NewGuid(), Media = StorageMedia.Network, VerifyIntervalDays = 30 };
        c.Save(path);
        StringAssert.Contains(File.ReadAllText(path), "\"media\": \"network\"");
        var back = RootConfig.Load(path);
        Assert.AreEqual(c.RootId, back.RootId);
        Assert.AreEqual(StorageMedia.Network, back.Media);
        Assert.AreEqual(30, back.VerifyIntervalDays);
    }

    [TestMethod]
    public void New_root_gets_catalog_folder_with_stable_id()
    {
        Guid id;
        using (var p = CatalogFolder.Open(_dir, new FakeFactory()))
        {
            Assert.AreEqual(CatalogOpenState.Created, p.OpenState);
            Assert.IsFalse(p.IsFallbackLocation);
            Assert.IsTrue(File.Exists(Path.Combine(_dir, ".par2manager", "root.json")));
            id = p.Config.RootId;
            Assert.AreNotEqual(Guid.Empty, id);
        }
        using (var p = CatalogFolder.Open(_dir, new FakeFactory()))
        {
            Assert.AreEqual(CatalogOpenState.Opened, p.OpenState);
            Assert.AreEqual(id, p.Config.RootId);
        }
    }

    [TestMethod]
    public void Root_open_elsewhere_cannot_be_opened_again_until_closed()
    {
        var first = CatalogFolder.Open(_dir, new FakeFactory());
        try
        {
            var e = Assert.ThrowsExactly<RootInUseException>(() => CatalogFolder.Open(_dir, new FakeFactory()));
            Assert.IsNotNull(e.Owner);
            Assert.AreEqual(Environment.MachineName, e.Owner.Machine);
            Assert.AreEqual(Environment.ProcessId, e.Owner.ProcessId);
            StringAssert.Contains(e.Message, "already open in another Par2 Manager on this computer");

            // Open anyway: no lock taken, and closing it leaves the holder's lock and note alone.
            using (var anyway = CatalogFolder.Open(_dir, new FakeFactory(), withoutLock: true))
                Assert.IsTrue(anyway.IsUnlocked);
            Assert.IsFalse(first.IsUnlocked);
            Assert.IsTrue(File.Exists(Path.Combine(_dir, ".par2manager", RootLock.InfoFileName)));
            Assert.ThrowsExactly<RootInUseException>(() => CatalogFolder.Open(_dir, new FakeFactory()));
        }
        finally
        {
            first.Dispose();
        }
        Assert.IsFalse(File.Exists(Path.Combine(_dir, ".par2manager", RootLock.InfoFileName)), "owner note removed on close");
        using var again = CatalogFolder.Open(_dir, new FakeFactory());
        Assert.AreEqual(CatalogOpenState.Opened, again.OpenState);
    }

    [TestMethod]
    public void Lock_owner_note_round_trips()
    {
        var dir = Path.Combine(_dir, "lockdir");
        Directory.CreateDirectory(dir);
        using (RootLock.Acquire(dir, _dir))
        {
            var e = Assert.ThrowsExactly<RootInUseException>(() => RootLock.Acquire(dir, _dir));
            Assert.AreEqual(_dir, e.RootPath);
            Assert.IsTrue((DateTime.UtcNow - e.Owner!.SinceUtc).Duration() < TimeSpan.FromMinutes(1));
        }
        using (RootLock.Acquire(dir, _dir)) { } // released
    }

    [TestMethod]
    public void Config_keys_missing_from_the_file_keep_their_defaults()
    {
        // An older root.json, or one edited by hand, lacks keys: those keep their defaults, not 0 or null.
        var path = Path.Combine(_dir, "partial.json");
        File.WriteAllText(path, "{ \"redundancyPercent\": 1.5 }");
        var loaded = RootConfig.Load(path);
        var defaults = new RootConfig();

        Assert.AreEqual(1.5, loaded.RedundancyPercent);
        Assert.AreEqual(defaults.RecoveryFileCount, loaded.RecoveryFileCount);
        Assert.AreEqual(defaults.LargeFileBytes, loaded.LargeFileBytes);
        Assert.AreEqual(defaults.VerifyIntervalDays, loaded.VerifyIntervalDays);
        Assert.AreEqual(defaults.CreateStrategy, loaded.CreateStrategy);
        CollectionAssert.AreEqual(defaults.ExcludedNames.ToList(), loaded.ExcludedNames.ToList());
    }

    [TestMethod]
    public void Config_without_root_id_gets_one_saved()
    {
        Directory.CreateDirectory(Path.Combine(_dir, ".par2manager"));
        File.WriteAllText(Path.Combine(_dir, ".par2manager", "root.json"), "{}");
        Guid first;
        using (var p = CatalogFolder.Open(_dir, new FakeFactory())) first = p.Config.RootId;
        using (var p = CatalogFolder.Open(_dir, new FakeFactory())) Assert.AreEqual(first, p.Config.RootId);
        Assert.AreNotEqual(Guid.Empty, first);
    }

    [TestMethod]
    public void Verify_is_written_to_store_and_log()
    {
        var t = DateTime.UtcNow;
        using var p = CatalogFolder.Open(_dir, new FakeFactory());
        p.RecordVerify(Verify(t), "x.par2");
        Assert.AreEqual(t, p.Store.LatestVerifies()[SetA].FinishedUtc);
        Assert.AreEqual(1, CatalogEvents.ToVerifyRecords(p.Log.ReadAll().Events).Count());
    }

    [TestMethod]
    public void Corrupt_catalog_without_backup_is_rebuilt_from_log()
    {
        var t = new DateTime(2026, 11, 1, 0, 0, 0, DateTimeKind.Utc);
        using (var p = CatalogFolder.Open(_dir, new FakeFactory()))
        {
            p.RecordVerify(Verify(t), "x.par2");
            p.RecordVerify(Verify(t.AddDays(1)), "x.par2");
        }
        File.Delete(Path.Combine(_dir, ".par2manager", "catalog.db.bak"));
        File.WriteAllText(Path.Combine(_dir, ".par2manager", "catalog.db"), FakeFactory.Corrupt);

        using var q = CatalogFolder.Open(_dir, new FakeFactory());
        Assert.AreEqual(CatalogOpenState.RebuiltFromLog, q.OpenState);
        Assert.AreEqual(2, q.Store.VerifyHistory(SetA).Count);
        Assert.AreEqual(1, Directory.GetFiles(Path.Combine(_dir, ".par2manager"), "catalog.db.corrupt-*").Length);
    }

    [TestMethod]
    public void Corrupt_catalog_is_restored_from_backup()
    {
        using (var p = CatalogFolder.Open(_dir, new FakeFactory()))
            p.RecordVerify(Verify(DateTime.UtcNow), "x.par2");
        Assert.IsTrue(File.Exists(Path.Combine(_dir, ".par2manager", "catalog.db.bak")));
        File.WriteAllText(Path.Combine(_dir, ".par2manager", "catalog.db"), FakeFactory.Corrupt);

        using var q = CatalogFolder.Open(_dir, new FakeFactory());
        Assert.AreEqual(CatalogOpenState.RestoredFromBackup, q.OpenState);
        // The fake store does not persist rows, so all logged verifies are newer than its contents and replayed.
        Assert.AreEqual(1, q.Store.VerifyHistory(SetA).Count);
    }

    [TestMethod]
    public void Lost_catalog_with_log_is_rebuilt()
    {
        using (var p = CatalogFolder.Open(_dir, new FakeFactory()))
            p.RecordVerify(Verify(DateTime.UtcNow), "x.par2");
        File.Delete(Path.Combine(_dir, ".par2manager", "catalog.db"));

        using var q = CatalogFolder.Open(_dir, new FakeFactory());
        Assert.AreEqual(CatalogOpenState.RebuiltFromLog, q.OpenState);
        Assert.AreEqual(1, q.Store.VerifyHistory(SetA).Count);
    }

    /// <summary>
    /// Stands in for SQLite: the database file is a marker ("ok" or "corrupt"); rows live in memory.
    /// BackupTo writes a marker too, so the recovery paths in CatalogFolder can be exercised.
    /// </summary>
    private sealed class FakeFactory : ICatalogStoreFactory
    {
        public const string Corrupt = "corrupt";

        public ICatalogStore Open(string dbPath, StorageMedia media)
        {
            if (File.Exists(dbPath) && File.ReadAllText(dbPath) == Corrupt)
                throw new CatalogCorruptException(dbPath, "fake damage");
            if (!File.Exists(dbPath)) File.WriteAllText(dbPath, "ok");
            return new Store();
        }

        private sealed class Store : ICatalogStore
        {
            private readonly InMemoryCatalogStore _inner = new();
            public void SaveIndex(Core.Indexing.RootIndex index, DateTime utc) => _inner.SaveIndex(index, utc);
            public DateTime? LastIndexedUtc => _inner.LastIndexedUtc;
            public void RecordVerify(VerifyRecord record) => _inner.RecordVerify(record);
            public IReadOnlyDictionary<Par2Id, VerifyRecord> LatestVerifies() => _inner.LatestVerifies();
            public IReadOnlyList<VerifyRecord> VerifyHistory(Par2Id setId) => _inner.VerifyHistory(setId);
            public IReadOnlyList<Core.Indexing.ConfirmedRename> Renames() => _inner.Renames();
            public void ReplaceRenames(IReadOnlyList<Core.Indexing.ConfirmedRename> renames) => _inner.ReplaceRenames(renames);
            public void BackupTo(string path) => File.WriteAllText(path, "ok");
            public void Dispose() { }
        }
    }
}

[TestClass]
public sealed class MediaDetectorTests
{
    [TestMethod]
    public void Detects_the_medium_of_the_temp_folder()
    {
        var media = MediaDetector.Detect(Path.GetTempPath());
        if (!OperatingSystem.IsWindows() && !OperatingSystem.IsLinux()) Assert.Inconclusive("Windows and Linux only.");
        // Containers and VMs may hide the disk type (overlay file systems, virtual disks); a real machine reports one.
        if (media == StorageMedia.Unknown) Assert.Inconclusive("The disk did not report a type here.");
        Assert.IsTrue(media is StorageMedia.Hdd or StorageMedia.Ssd or StorageMedia.Network);
    }

    [TestMethod]
    public void Unc_paths_are_network() => Assert.AreEqual(StorageMedia.Network, MediaDetector.Detect(@"\\nas\media"));
}

[TestClass]
public sealed class VolumeSpaceTests
{
    [TestMethod]
    public void Free_space_is_reported_for_a_folder_that_is_not_a_drive_root()
    {
        var dir = Directory.CreateTempSubdirectory("catalog-space-").FullName;
        try { Assert.IsTrue(Par2Manager.Core.Catalog.VolumeSpace.Available(dir) > 0); }
        finally { Directory.Delete(dir); }
    }

    [TestMethod]
    public void Unreachable_share_gives_unknown_instead_of_throwing()
    {
        if (!OperatingSystem.IsWindows()) Assert.Inconclusive("UNC paths are Windows-only.");
        Assert.IsNull(Par2Manager.Core.Catalog.VolumeSpace.Available(@"\\par2manager-no-such-host.invalid\share"));
    }
}

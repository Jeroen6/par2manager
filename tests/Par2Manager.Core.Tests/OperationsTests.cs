using Par2Manager.Core.Catalog;
using Par2Manager.Core.Engine;
using Par2Manager.Core.Indexing;
using Par2Manager.Core.Jobs;
using Par2Manager.Core.Operations;
using Par2Manager.Core.Planning;

namespace Par2Manager.Core.Tests;

/// <summary>Verify and repair through the services, recorded in a .par2manager catalog, with the real engine.</summary>
[TestClass]
public sealed class OperationsTests
{
    private static Par2Engine? _engine;
    private string _root = null!;

    [ClassInitialize]
    public static void Setup(TestContext _)
    {
        _engine = Par2Engine.Locate();
        if (_engine is null) Assert.Inconclusive("par2 not found: run tools/build-par2.* or set PAR2_EXE.");
    }

    [TestInitialize]
    public async Task Init()
    {
        _root = Path.Combine(Path.GetTempPath(), "par2manager-ops-" + Guid.NewGuid().ToString("N")[..8]);
        Directory.CreateDirectory(Path.Combine(_root, "photos"));
        var rnd = new Random(11);
        foreach (var n in new[] { "a.jpg", "b.jpg", "c.jpg" })
        {
            var b = new byte[30_000];
            rnd.NextBytes(b);
            File.WriteAllBytes(P($"photos/{n}"), b);
        }
        var r = await _engine!.CreateAsync(new Par2CreateRequest
        {
            Par2Path = P("photos/photos.par2"),
            BasePath = P("photos"),
            Files = [P("photos/a.jpg"), P("photos/b.jpg"), P("photos/c.jpg")],
            RedundancyPercent = 50, // a whole missing 30 KB file needs 8 of the 24 blocks
            BlockSize = 4096,
            RecoveryFileCount = 2,
        });
        Assert.AreEqual(Par2ExitCode.Success, r.ExitCode, r.Output);
        // Data older than its parity, as on a real archive.
        foreach (var f in Directory.GetFiles(P("photos"), "*.jpg"))
            File.SetLastWriteTimeUtc(f, DateTime.UtcNow.AddDays(-30));
    }

    [TestCleanup]
    public void Clean() => Directory.Delete(_root, recursive: true);

    private string P(string rel) => Path.Combine(_root, rel.Replace('/', Path.DirectorySeparatorChar));

    /// <summary>Bitrot: bytes change, size and modification time do not.</summary>
    private void Rot(string rel)
    {
        var path = P(rel);
        var time = File.GetLastWriteTimeUtc(path);
        using (var fs = File.OpenWrite(path)) { fs.Position = 10_000; fs.Write(new byte[64]); }
        File.SetLastWriteTimeUtc(path, time);
    }

    private static FileNode Node(FolderNode root, string rel) =>
        root.Folders["photos"].Files.Single(f => f.RelPath == rel);

    [TestMethod]
    public void A_cancelled_index_stops_and_saves_nothing()
    {
        using var catalog = CatalogFolder.Open(_root, new InMemoryCatalogStoreFactory());
        var events = catalog.Log.ReadAll().Events.Count();
        using var cts = new CancellationTokenSource();
        cts.Cancel();
        Assert.ThrowsExactly<OperationCanceledException>(() => catalog.Index(cts.Token));
        Assert.AreEqual(events, catalog.Log.ReadAll().Events.Count(), "no indexed event");
        Assert.IsNull(catalog.Store.LastIndexedUtc);
        Assert.IsTrue(catalog.Index().Files.Count > 0, "a later index still works");
    }

    [TestMethod]
    public async Task Verify_records_ok_and_files_become_intact()
    {
        using var catalog = CatalogFolder.Open(_root, new InMemoryCatalogStoreFactory());
        var index = catalog.Index();
        Assert.AreEqual(Health.Unverified, Node(CoverageTree.Build(index, catalog.HealthContext()), "photos/a.jpg").Health);

        var results = await new VerifyService(catalog, _engine!).VerifyNodeAsync(index, "photos");
        Assert.AreEqual(1, results.Count);
        Assert.AreEqual(VerifyOutcome.Ok, results[0].Record.Outcome);

        var tree = CoverageTree.Build(index, catalog.HealthContext());
        Assert.AreEqual(Health.Intact, tree.Folders["photos"].Health);
        Assert.AreEqual(1, CatalogEvents.ToVerifyRecords(catalog.Log.ReadAll().Events).Count());
    }

    [TestMethod]
    public async Task Bitrot_is_found_per_file_and_repaired()
    {
        using var catalog = CatalogFolder.Open(_root, new InMemoryCatalogStoreFactory());
        Rot("photos/b.jpg");
        var index = catalog.Index();
        Assert.AreEqual(MemberStatus.Covered, index.Sets[0].Members.Single(m => m.Name == "b.jpg").Status, "bitrot is invisible to the index");

        var verify = await new VerifyService(catalog, _engine!).VerifySetAsync(index.Sets[0]);
        Assert.AreEqual(VerifyOutcome.Damaged, verify.Record.Outcome);
        CollectionAssert.AreEqual(new[] { "photos/b.jpg" }, verify.Record.DamagedFiles.ToArray());
        var tree = CoverageTree.Build(index, catalog.HealthContext());
        Assert.AreEqual(Health.Damaged, Node(tree, "photos/b.jpg").Health);
        Assert.AreEqual(Health.Intact, Node(tree, "photos/a.jpg").Health);

        var originalTime = File.GetLastWriteTimeUtc(P("photos/b.jpg"));
        var repair = await new RepairService(catalog, _engine!).RepairSetAsync(index.Sets[0]);
        Assert.IsTrue(repair.Success, repair.Run.Engine.Output);
        CollectionAssert.AreEqual(new[] { "photos/b.jpg" }, repair.Repaired.ToArray());
        CollectionAssert.AreEqual(new[] { "photos/b.jpg.damaged" }, repair.KeptOriginals.ToArray());
        Assert.AreEqual(originalTime, File.GetLastWriteTimeUtc(P("photos/b.jpg")), "repaired file keeps the original time");

        index = catalog.Index();
        tree = CoverageTree.Build(index, catalog.HealthContext());
        Assert.AreEqual(Health.Intact, tree.Folders["photos"].Health);
        Assert.IsTrue(index.Excluded.Contains("photos/b.jpg.damaged"));
        Assert.IsTrue(catalog.Log.ReadAll().Events.Any(e => e.Type == CatalogEventType.Repaired));
    }

    [TestMethod]
    public async Task Assessment_of_bitrot_from_record_and_from_a_check()
    {
        using var catalog = CatalogFolder.Open(_root, new InMemoryCatalogStoreFactory());
        Rot("photos/b.jpg");
        var index = catalog.Index();
        var set = index.Sets[0];
        Assert.AreEqual(RepairVerdict.Unknown, RepairAssessor.FromRecord(set, null, _root).Verdict, "nothing known before a verify");

        var run = await new VerifyService(catalog, _engine!).VerifySetAsync(set);
        var latest = catalog.Store.LatestVerifies();
        CollectionAssert.AreEqual(new[] { set }, RepairAssessor.DamagedSetsUnder(index, "photos", latest).ToArray());

        var stored = RepairAssessor.FromRecord(set, latest[set.RecoverySetId], _root);
        Assert.AreEqual(RepairVerdict.Repairable, stored.Verdict);
        Assert.AreEqual(1, stored.DamagedBlocks);
        Assert.AreEqual(12, stored.RecoveryBlocks);
        var file = stored.Files.Single();
        Assert.AreEqual("photos/b.jpg", file.RelPath);
        Assert.AreEqual(DamageCause.Bitrot, file.Cause, "same size, older than the set");
        Assert.IsNull(file.BlocksFound); // a stored verify has no per-file block counts

        var fresh = RepairAssessor.FromRun(run, _root);
        Assert.IsTrue(fresh.Fresh);
        Assert.AreEqual(RepairVerdict.Repairable, fresh.Verdict);
        Assert.AreEqual(7, fresh.Files.Single().BlocksFound);
        Assert.AreEqual(8, fresh.Files.Single().BlocksTotal);
    }

    [TestMethod]
    public async Task Assessment_tells_an_edit_and_a_missing_file_apart_from_bitrot()
    {
        using var catalog = CatalogFolder.Open(_root, new InMemoryCatalogStoreFactory());
        File.AppendAllText(P("photos/c.jpg"), "edited"); // newer and larger
        File.Delete(P("photos/a.jpg"));
        var index = catalog.Index();
        var set = index.Sets[0];

        var before = RepairAssessor.FromRecord(set, null, _root);
        Assert.AreEqual(RepairVerdict.Unknown, before.Verdict);
        Assert.AreEqual(DamageCause.Gone, before.Files.Single().Cause, "only the missing file is known before a check");

        var fresh = RepairAssessor.FromRun(await new VerifyService(catalog, _engine!).VerifySetAsync(set), _root);
        Assert.AreEqual(RepairVerdict.Repairable, fresh.Verdict);
        var gone = fresh.Files.Single(f => f.RelPath == "photos/a.jpg");
        Assert.AreEqual(DamageCause.Gone, gone.Cause);
        Assert.AreEqual(0, gone.BlocksFound);
        Assert.AreEqual(8, gone.BlocksTotal);
        var edited = fresh.Files.Single(f => f.RelPath == "photos/c.jpg");
        Assert.AreEqual(DamageCause.PossibleEdit, edited.Cause);
        Assert.AreEqual(30_000, edited.ProtectedSize);
        Assert.AreEqual(30_006, edited.CurrentSize);
    }

    [TestMethod]
    public async Task Assessment_reports_how_many_blocks_are_short()
    {
        using var catalog = CatalogFolder.Open(_root, new InMemoryCatalogStoreFactory());
        foreach (var n in new[] { "b.jpg", "c.jpg" }) // 16 of 24 blocks gone, 12 recovery blocks
        {
            var t = File.GetLastWriteTimeUtc(P($"photos/{n}"));
            File.WriteAllBytes(P($"photos/{n}"), new byte[30_000]);
            File.SetLastWriteTimeUtc(P($"photos/{n}"), t);
        }
        var set = catalog.Index().Sets[0];
        var fresh = RepairAssessor.FromRun(await new VerifyService(catalog, _engine!).VerifySetAsync(set), _root);
        Assert.AreEqual(RepairVerdict.NotRepairable, fresh.Verdict);
        Assert.AreEqual(4, fresh.BlocksShort);
        Assert.AreEqual(4, RepairAssessor.FromRecord(set, catalog.Store.LatestVerifies()[set.RecoverySetId], _root).BlocksShort);
    }

    [TestMethod]
    public async Task Repair_can_discard_the_damaged_original()
    {
        using var catalog = CatalogFolder.Open(_root, new InMemoryCatalogStoreFactory());
        Rot("photos/b.jpg");
        var set = catalog.Index().Sets[0];
        var originalTime = File.GetLastWriteTimeUtc(P("photos/b.jpg"));
        var repair = await new RepairService(catalog, _engine!).RepairSetAsync(set, keepOriginals: false);
        Assert.IsTrue(repair.Success, repair.Run.Engine.Output);
        Assert.AreEqual(0, repair.KeptOriginals.Count);
        Assert.IsFalse(Directory.EnumerateFiles(P("photos")).Any(f => f.EndsWith(".damaged") || f.EndsWith(".1")));
        Assert.AreEqual(originalTime, File.GetLastWriteTimeUtc(P("photos/b.jpg")));
    }

    [TestMethod]
    public async Task Missing_file_is_restored_and_counts_as_intact()
    {
        using var catalog = CatalogFolder.Open(_root, new InMemoryCatalogStoreFactory());
        File.Delete(P("photos/c.jpg"));
        var index = catalog.Index();
        Assert.AreEqual(Health.Gone, CoverageTree.Build(index, catalog.HealthContext()).Folders["photos"].Health);

        var repair = await new RepairService(catalog, _engine!).RepairSetAsync(index.Sets[0]);
        Assert.IsTrue(repair.Success, repair.Run.Engine.Output);
        Assert.AreEqual(0, repair.KeptOriginals.Count);

        // The restored file is newer than the set, but the repair verified it afterwards.
        index = catalog.Index();
        var c = Node(CoverageTree.Build(index, catalog.HealthContext()), "photos/c.jpg");
        Assert.AreEqual(Health.Intact, c.Health);
    }

    [TestMethod]
    public async Task Jobs_verify_report_damage_repair_and_create()
    {
        using var catalog = CatalogFolder.Open(_root, new InMemoryCatalogStoreFactory());
        Rot("photos/b.jpg");
        var set = catalog.Index().Sets.Single();
        using var queue = new JobQueue(() => 2);

        var verify = queue.Verify(catalog, _engine!, set);
        await queue.WhenIdleAsync();
        Assert.AreEqual(JobState.Succeeded, verify.State);
        Assert.IsTrue(verify.Attention);
        StringAssert.Contains(verify.Result, "repairable");

        var repair = queue.Repair(catalog, _engine!, set, keepOriginals: true);
        await queue.WhenIdleAsync();
        Assert.AreEqual(JobState.Succeeded, repair.State, repair.Result);
        StringAssert.Contains(repair.Result, "photos/b.jpg");

        File.WriteAllBytes(P("photos/new.bin"), new byte[50_000]);
        var plan = new CreatePlanner(catalog.Config).Plan(catalog.Index(), "photos/new.bin", PlanMode.PerFile);
        var create = queue.Create(catalog, _engine!, plan.Sets.Single(), plan);
        await queue.WhenIdleAsync();
        Assert.AreEqual(JobState.Succeeded, create.State, create.Result);
        Assert.IsTrue(File.Exists(P("photos/new.bin.par2")));
    }

    [TestMethod]
    public async Task A_create_that_reads_back_intact_counts_as_checked_at_creation()
    {
        using var catalog = CatalogFolder.Open(_root, new InMemoryCatalogStoreFactory());
        Directory.CreateDirectory(P("docs"));
        var bytes = new byte[60_000];
        new Random(5).NextBytes(bytes);
        File.WriteAllBytes(P("docs/manual.pdf"), bytes);
        File.SetLastWriteTimeUtc(P("docs/manual.pdf"), DateTime.UtcNow.AddDays(-1));
        var before = catalog.Index();

        var plan = new CreatePlanner(catalog.Config).Plan(before, "docs", PlanMode.PerFolder);
        using var queue = new JobQueue(() => 1);
        var create = queue.Create(catalog, _engine!, plan.Sets.Single(), plan);
        await queue.WhenIdleAsync();
        Assert.AreEqual(JobState.Succeeded, create.State, create.Result);
        Assert.IsFalse(create.Attention, create.Result);
        StringAssert.Contains(create.Result, "read back intact");

        var after = catalog.Refresh(before, create.Touches);
        var set = after.Coverage["docs/manual.pdf"].Single();
        var record = catalog.HealthContext().LatestVerifies[set.RecoverySetId];
        Assert.AreEqual(VerifyKind.AtCreation, record.Kind);
        Assert.AreEqual(VerifyOutcome.Ok, record.Outcome);
        var docs = CoverageTree.Build(after, catalog.HealthContext()).Folders["docs"];
        Assert.AreEqual(Health.Intact, docs.Health);
        // The log carries the kind, so a rebuilt catalog keeps it.
        var logged = CatalogEvents.ToVerifyRecords(catalog.Log.ReadAll().Events).Last();
        Assert.AreEqual(VerifyKind.AtCreation, logged.Kind);
    }

    [TestMethod]
    public void Read_back_finds_damage_in_recovery_data_that_indexing_skips()
    {
        var vol = Directory.GetFiles(P("photos"), "*.vol*.par2").OrderBy(f => f).First();
        var all = Directory.GetFiles(P("photos"), "*.par2");
        var id = Par2Manager.Core.Par2.Par2FileReader.Read(P("photos/photos.par2")).RecoverySetIds.Single();
        int blocks = all.Sum(f => Par2Manager.Core.Par2.Par2FileReader.Read(f).RecoverySliceCount);
        Assert.IsNull(CreateService.ReadBack(all, id, blocks));

        // Bitrot in the middle of a recovery block: invisible to indexing, found by the full read.
        var b = File.ReadAllBytes(vol);
        b[b.Length / 2] ^= 0x5A;
        File.WriteAllBytes(vol, b);
        Assert.AreEqual(0, Par2Manager.Core.Par2.Par2FileReader.Read(vol).DamagedPackets);
        Assert.AreEqual(1, Par2Manager.Core.Par2.Par2FileReader.Read(vol, checkRecoveryData: true).DamagedPackets);
        StringAssert.Contains(CreateService.ReadBack(all, id, blocks), "damaged packet");
        Assert.IsNotNull(CreateService.ReadBack(all, id, blocks + 1), "a missing recovery block is a problem too");
    }

    [TestMethod]
    public async Task Refresh_after_a_create_adds_the_new_set_and_keeps_the_others()
    {
        using var catalog = CatalogFolder.Open(_root, new InMemoryCatalogStoreFactory());
        Directory.CreateDirectory(P("docs/sub"));
        File.WriteAllBytes(P("docs/manual.pdf"), new byte[20_000]);
        File.WriteAllBytes(P("docs/sub/deep.txt"), new byte[5_000]); // a subfolder: not part of the refresh
        var before = catalog.Index();
        var photos = before.Sets.Single();

        var plan = new CreatePlanner(catalog.Config).Plan(before, "docs/manual.pdf", PlanMode.PerFile);
        using var queue = new JobQueue(() => 1);
        var create = queue.Create(catalog, _engine!, plan.Sets.Single(), plan);
        await queue.WhenIdleAsync();
        Assert.AreEqual(JobState.Succeeded, create.State, create.Result);
        CollectionAssert.AreEqual(new[] { "docs" }, create.Touches.ToArray());

        var after = catalog.Refresh(before, create.Touches);
        Assert.AreEqual(2, after.Sets.Count);
        Assert.IsTrue(after.Sets.Contains(photos), "a set outside the refreshed folders is kept as it was");
        Assert.IsTrue(after.Coverage.ContainsKey("docs/manual.pdf"));
        Assert.IsTrue(after.Files.ContainsKey("docs/sub/deep.txt"), "files in subfolders stay in the index");

        var full = catalog.Index();
        CollectionAssert.AreEquivalent(full.Files.Keys.ToList(), after.Files.Keys.ToList());
        CollectionAssert.AreEquivalent(full.Coverage.Keys.ToList(), after.Coverage.Keys.ToList());
        CollectionAssert.AreEquivalent(full.Sets.Select(x => x.Par2Files[0]).ToList(), after.Sets.Select(x => x.Par2Files[0]).ToList());
    }

    [TestMethod]
    public async Task Refresh_after_a_repair_finds_the_restored_file()
    {
        using var catalog = CatalogFolder.Open(_root, new InMemoryCatalogStoreFactory());
        File.Delete(P("photos/a.jpg"));
        var before = catalog.Index();
        var set = before.Sets.Single();
        Assert.IsFalse(before.Files.ContainsKey("photos/a.jpg"));

        using var queue = new JobQueue(() => 1);
        var repair = queue.Repair(catalog, _engine!, set, keepOriginals: true);
        await queue.WhenIdleAsync();
        Assert.AreEqual(JobState.Succeeded, repair.State, repair.Result);

        var after = catalog.Refresh(before, repair.Touches);
        Assert.IsTrue(after.Files.ContainsKey("photos/a.jpg"));
        Assert.IsTrue(after.Coverage.ContainsKey("photos/a.jpg"));
        Assert.AreEqual(Health.Intact, Node(CoverageTree.Build(after, catalog.HealthContext()), "photos/a.jpg").Health);
    }

    [TestMethod]
    public async Task Create_jobs_report_progress_while_running()
    {
        var bytes = new byte[40 << 20];
        new Random(2).NextBytes(bytes);
        File.WriteAllBytes(P("photos/big.bin"), bytes);
        using var catalog = CatalogFolder.Open(_root, new InMemoryCatalogStoreFactory());
        var plan = new CreatePlanner(catalog.Config).Plan(catalog.Index(), "photos/big.bin", PlanMode.PerFile);
        using var queue = new JobQueue(() => 1);
        var seen = new System.Collections.Concurrent.ConcurrentQueue<(JobState State, string Phase, double Percent)>();
        queue.Changed += j => seen.Enqueue((j.State, j.Phase, j.Percent));
        var job = queue.Create(catalog, _engine!, plan.Sets.Single(), plan);
        await queue.WhenIdleAsync();
        Assert.AreEqual(JobState.Succeeded, job.State, job.Result);
        var running = seen.Where(e => e.State == JobState.Running && e.Percent is > 0 and < 100).ToList();
        Assert.IsTrue(running.Count >= 3, $"progress while running: {string.Join(" | ", seen)}");
        Assert.IsTrue(running.All(e => e.Phase == "Computing"));
    }

    [TestMethod]
    public async Task Parallel_verifies_record_every_set_once()
    {
        // Three more per-file sets next to the folder set: four sets, verified four at a time.
        foreach (var n in new[] { "a.jpg", "b.jpg", "c.jpg" })
        {
            var r = await _engine!.CreateAsync(new Par2CreateRequest
            {
                Par2Path = P($"photos/{n}.par2"), BasePath = P("photos"), Files = [P($"photos/{n}")], RedundancyPercent = 10, BlockSize = 4096,
            });
            Assert.AreEqual(Par2ExitCode.Success, r.ExitCode, r.Output);
        }
        using var catalog = CatalogFolder.Open(_root, new InMemoryCatalogStoreFactory());
        var index = catalog.Index();
        int completed = 0;
        var results = await new VerifyService(catalog, _engine!).VerifyNodeAsync(index, "", parallel: 4,
            completed: _ => Interlocked.Increment(ref completed));

        Assert.AreEqual(4, results.Count);
        Assert.AreEqual(4, completed);
        Assert.IsTrue(results.All(r => r.Record.Outcome == VerifyOutcome.Ok));
        Assert.AreEqual(4, catalog.Store.LatestVerifies().Count);
        Assert.AreEqual(4, CatalogEvents.ToVerifyRecords(catalog.Log.ReadAll().Events).Count());
        Assert.AreEqual(0, catalog.Log.ReadAll().CorruptLines);
    }

    [TestMethod]
    public void Parallel_jobs_follow_the_medium()
    {
        Assert.AreEqual(2, new RootConfig { Media = StorageMedia.Ssd }.EffectiveParallelJobs);
        Assert.AreEqual(1, new RootConfig { Media = StorageMedia.Hdd }.EffectiveParallelJobs);
        Assert.AreEqual(1, new RootConfig { Media = StorageMedia.Network }.EffectiveParallelJobs);
        Assert.AreEqual(1, new RootConfig { Media = StorageMedia.Unknown }.EffectiveParallelJobs);
        Assert.AreEqual(4, new RootConfig { Media = StorageMedia.Hdd, ParallelJobs = 4 }.EffectiveParallelJobs);
    }

    [TestMethod]
    public void Sets_under_a_path_include_sets_naming_missing_files()
    {
        File.Delete(P("photos/a.jpg"));
        var index = RootIndexer.Index(_root);
        Assert.AreEqual(1, VerifyService.SetsUnder(index, "photos/a.jpg").Count);
        Assert.AreEqual(1, VerifyService.SetsUnder(index, "").Count);
        Assert.AreEqual(0, VerifyService.SetsUnder(index, "photo").Count);
    }
}


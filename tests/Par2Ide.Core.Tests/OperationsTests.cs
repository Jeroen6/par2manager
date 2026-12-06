using Par2Ide.Core.Catalog;
using Par2Ide.Core.Engine;
using Par2Ide.Core.Indexing;
using Par2Ide.Core.Operations;

namespace Par2Ide.Core.Tests;

/// <summary>Verify and repair through the services, recorded in a .paride catalog, with the real engine.</summary>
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
        _root = Path.Combine(Path.GetTempPath(), "par2ide-ops-" + Guid.NewGuid().ToString("N")[..8]);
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
    public async Task Verify_records_ok_and_files_become_intact()
    {
        using var paride = ParideFolder.Open(_root, new InMemoryCatalogStoreFactory());
        var index = paride.Index();
        Assert.AreEqual(Health.Unverified, Node(CoverageTree.Build(index, paride.HealthContext()), "photos/a.jpg").Health);

        var results = await new VerifyService(paride, _engine!).VerifyNodeAsync(index, "photos");
        Assert.AreEqual(1, results.Count);
        Assert.AreEqual(VerifyOutcome.Ok, results[0].Record.Outcome);

        var tree = CoverageTree.Build(index, paride.HealthContext());
        Assert.AreEqual(Health.Intact, tree.Folders["photos"].Health);
        Assert.AreEqual(1, CatalogEvents.ToVerifyRecords(paride.Log.ReadAll().Events).Count());
    }

    [TestMethod]
    public async Task Bitrot_is_found_per_file_and_repaired()
    {
        using var paride = ParideFolder.Open(_root, new InMemoryCatalogStoreFactory());
        Rot("photos/b.jpg");
        var index = paride.Index();
        Assert.AreEqual(MemberStatus.Covered, index.Sets[0].Members.Single(m => m.Name == "b.jpg").Status, "bitrot is invisible to the index");

        var verify = await new VerifyService(paride, _engine!).VerifySetAsync(index.Sets[0]);
        Assert.AreEqual(VerifyOutcome.Damaged, verify.Record.Outcome);
        CollectionAssert.AreEqual(new[] { "photos/b.jpg" }, verify.Record.DamagedFiles.ToArray());
        var tree = CoverageTree.Build(index, paride.HealthContext());
        Assert.AreEqual(Health.Damaged, Node(tree, "photos/b.jpg").Health);
        Assert.AreEqual(Health.Intact, Node(tree, "photos/a.jpg").Health);

        var originalTime = File.GetLastWriteTimeUtc(P("photos/b.jpg"));
        var repair = await new RepairService(paride, _engine!).RepairSetAsync(index.Sets[0]);
        Assert.IsTrue(repair.Success, repair.Run.Engine.Output);
        CollectionAssert.AreEqual(new[] { "photos/b.jpg" }, repair.Repaired.ToArray());
        CollectionAssert.AreEqual(new[] { "photos/b.jpg.damaged" }, repair.KeptOriginals.ToArray());
        Assert.AreEqual(originalTime, File.GetLastWriteTimeUtc(P("photos/b.jpg")), "repaired file keeps the original time");

        index = paride.Index();
        tree = CoverageTree.Build(index, paride.HealthContext());
        Assert.AreEqual(Health.Intact, tree.Folders["photos"].Health);
        Assert.IsTrue(index.Excluded.Contains("photos/b.jpg.damaged"));
        Assert.IsTrue(paride.Log.ReadAll().Events.Any(e => e.Type == CatalogEventType.Repaired));
    }

    [TestMethod]
    public async Task Missing_file_is_restored_and_counts_as_intact()
    {
        using var paride = ParideFolder.Open(_root, new InMemoryCatalogStoreFactory());
        File.Delete(P("photos/c.jpg"));
        var index = paride.Index();
        Assert.AreEqual(Health.Gone, CoverageTree.Build(index, paride.HealthContext()).Folders["photos"].Health);

        var repair = await new RepairService(paride, _engine!).RepairSetAsync(index.Sets[0]);
        Assert.IsTrue(repair.Success, repair.Run.Engine.Output);
        Assert.AreEqual(0, repair.KeptOriginals.Count);

        // The restored file is newer than the set, but the repair verified it afterwards.
        index = paride.Index();
        var c = Node(CoverageTree.Build(index, paride.HealthContext()), "photos/c.jpg");
        Assert.AreEqual(Health.Intact, c.Health);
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
        using var paride = ParideFolder.Open(_root, new InMemoryCatalogStoreFactory());
        var index = paride.Index();
        int completed = 0;
        var results = await new VerifyService(paride, _engine!).VerifyNodeAsync(index, "", parallel: 4,
            completed: _ => Interlocked.Increment(ref completed));

        Assert.AreEqual(4, results.Count);
        Assert.AreEqual(4, completed);
        Assert.IsTrue(results.All(r => r.Record.Outcome == VerifyOutcome.Ok));
        Assert.AreEqual(4, paride.Store.LatestVerifies().Count);
        Assert.AreEqual(4, CatalogEvents.ToVerifyRecords(paride.Log.ReadAll().Events).Count());
        Assert.AreEqual(0, paride.Log.ReadAll().CorruptLines);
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

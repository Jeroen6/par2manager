using Par2Manager.Core.Catalog;
using Par2Manager.Core.Engine;
using Par2Manager.Core.Indexing;
using Par2Manager.Core.Operations;

namespace Par2Manager.Core.Tests;

/// <summary>Renamed files (doc/spec.md, Renamed files): found by par2 among same-size candidates, stored only when
/// confirmed, shown under the new name, and given their own name back by a repair. With the real engine.</summary>
[TestClass]
public sealed class RenameTests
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
        _root = Path.Combine(Path.GetTempPath(), "par2manager-ren-" + Guid.NewGuid().ToString("N")[..8]);
        Directory.CreateDirectory(Path.Combine(_root, "show"));
        var rnd = new Random(5);
        foreach (var n in new[] { "s01e01.mkv", "s01e02.mkv", "s01e03.mkv" })
            File.WriteAllBytes(P($"show/{n}"), Bytes(rnd));
        var r = await _engine!.CreateAsync(new Par2CreateRequest
        {
            Par2Path = P("show/show.par2"),
            BasePath = P("show"),
            Files = [P("show/s01e01.mkv"), P("show/s01e02.mkv"), P("show/s01e03.mkv")],
            RedundancyPercent = 50,
            BlockSize = 4096,
            RecoveryFileCount = 1,
        });
        Assert.AreEqual(Par2ExitCode.Success, r.ExitCode, r.Output);
        foreach (var f in Directory.GetFiles(P("show"), "*.mkv"))
            File.SetLastWriteTimeUtc(f, DateTime.UtcNow.AddDays(-30));

        // An episode renamed, and an unrelated file of the same size that only looks like a candidate.
        File.Move(P("show/s01e01.mkv"), P("show/Show - s01e01 - Pilot.mkv"));
        File.WriteAllBytes(P("show/s01e04.mkv"), Bytes(new Random(99)));
    }

    [TestCleanup]
    public void Clean() => Directory.Delete(_root, recursive: true);

    private static byte[] Bytes(Random rnd)
    {
        var b = new byte[30_000];
        rnd.NextBytes(b);
        return b;
    }

    private string P(string rel) => Path.Combine(_root, rel.Replace('/', Path.DirectorySeparatorChar));

    private const string Renamed = "show/Show - s01e01 - Pilot.mkv";

    [TestMethod]
    public async Task Verify_confirms_the_rename_and_the_file_shows_intact_under_its_new_name()
    {
        using var catalog = CatalogFolder.Open(_root, new InMemoryCatalogStoreFactory());
        var index = catalog.Index();
        var set = index.Sets.Single();
        Assert.AreEqual(MemberStatus.Missing, set.Members.Single(m => m.Name == "s01e01.mkv").Status);
        CollectionAssert.AreEquivalent(new[] { Renamed, "show/s01e04.mkv" }, RenameCandidates.For(index, set).ToArray(),
            "same-size files without parity are candidates");

        var run = await new VerifyService(catalog, _engine!).VerifySetAsync(set, index: index);
        Assert.AreEqual(VerifyOutcome.Ok, run.Record.Outcome, run.Engine.Output);
        Assert.AreEqual(0, run.Record.DamagedFiles.Count);
        var stored = catalog.Store.Renames().Single();
        Assert.AreEqual(Renamed, stored.RelPath, "only the confirmed match is stored, not the other candidate");

        index = catalog.Index();
        var member = index.Sets.Single().Members.Single(m => m.Name == "s01e01.mkv");
        Assert.AreEqual(Renamed, member.ResolvedRelPath);
        Assert.AreEqual("show/s01e01.mkv", member.RenamedFrom);
        Assert.AreEqual(MemberStatus.Covered, member.Status);

        var tree = CoverageTree.Build(index, catalog.HealthContext());
        var show = tree.Folders["show"];
        var node = show.Files.Single(f => f.RelPath == Renamed);
        Assert.AreEqual(Health.Intact, node.Health);
        Assert.AreEqual("show/s01e01.mkv", node.RenamedFrom);
        Assert.IsFalse(show.Files.Any(f => !f.OnDisk), "the old name is not shown as gone");
        Assert.AreEqual(Health.NoParity, show.Files.Single(f => f.RelPath == "show/s01e04.mkv").Health);
        Assert.AreEqual(1, show.RenamedCount);
        Assert.IsTrue(show.HasRenamedSet);

        // Later verifies pass the stored path straight away and stay OK.
        Assert.AreEqual(Renamed, RenameCandidates.For(index, index.Sets.Single()).Single());
        var again = await new VerifyService(catalog, _engine!).VerifySetAsync(index.Sets.Single(), index: index);
        Assert.AreEqual(VerifyOutcome.Ok, again.Record.Outcome, again.Engine.Output);
        Assert.AreEqual(1, catalog.Store.Renames().Count);
    }

    [TestMethod]
    public async Task A_rename_is_forgotten_when_the_file_changes()
    {
        using var catalog = CatalogFolder.Open(_root, new InMemoryCatalogStoreFactory());
        var index = catalog.Index();
        await new VerifyService(catalog, _engine!).VerifySetAsync(index.Sets.Single(), index: index);
        Assert.AreEqual(1, catalog.Store.Renames().Count);

        File.SetLastWriteTimeUtc(P(Renamed), DateTime.UtcNow);
        index = catalog.Index();
        Assert.AreEqual(MemberStatus.Missing, index.Sets.Single().Members.Single(m => m.Name == "s01e01.mkv").Status);
        Assert.AreEqual(0, catalog.Store.Renames().Count);
    }

    [TestMethod]
    public async Task Repair_gives_the_file_its_own_name_back_and_repairs_the_rest()
    {
        using var catalog = CatalogFolder.Open(_root, new InMemoryCatalogStoreFactory());
        var index = catalog.Index();
        await new VerifyService(catalog, _engine!).VerifySetAsync(index.Sets.Single(), index: index);
        index = catalog.Index();

        // Bitrot in another episode: the set is damaged; the renamed one is not.
        var path = P("show/s01e02.mkv");
        var time = File.GetLastWriteTimeUtc(path);
        using (var fs = File.OpenWrite(path)) { fs.Position = 10_000; fs.Write(new byte[64]); }
        File.SetLastWriteTimeUtc(path, time);
        var check = await new VerifyService(catalog, _engine!).VerifySetAsync(index.Sets.Single(), index: index);
        Assert.AreEqual(VerifyOutcome.Damaged, check.Record.Outcome);
        CollectionAssert.AreEqual(new[] { "show/s01e02.mkv" }, check.Record.DamagedFiles.ToArray());

        var o = await new RepairService(catalog, _engine!).RepairSetAsync(index.Sets.Single(), index: index);
        Assert.IsTrue(o.Success, o.Run.Engine.Output);
        CollectionAssert.AreEqual(new[] { "show/s01e01.mkv" }, o.Renamed.ToArray());
        Assert.IsTrue(File.Exists(P("show/s01e01.mkv")));
        Assert.IsFalse(File.Exists(P(Renamed)));
        Assert.IsTrue(File.Exists(P("show/s01e04.mkv")), "the other candidate is left alone");
        Assert.AreEqual(0, catalog.Store.Renames().Count);
    }

    [TestMethod]
    public void Parser_reads_matches_and_a_rename_alone_is_not_damage()
    {
        var p = new Par2OutputParser();
        foreach (var line in new[]
        {
            "Target: \"ep01.bin\" - missing.",
            "Target: \"ep02.bin\" - found.",
            "File: \"ep01-renamed.bin\" - is a match for \"ep01.bin\".",
            "File: \"other.bin\" - no data found.",
            "You have 2000 out of 2000 data blocks available.",
            "You have 100 recovery blocks available.",
        })
            p.Feed(line);
        var r = p.Result((int)Par2ExitCode.RepairPossible, "", TimeSpan.Zero);
        Assert.AreEqual(new Par2Match("ep01-renamed.bin", "ep01.bin"), r.Matches.Single());
        Assert.IsTrue(r.OnlyRenamed);
    }

    [TestMethod]
    public void Extra_files_go_after_the_par2_file_and_repair_takes_only_perfect_matches()
    {
        var args = Par2Engine.BuildArgs("r", "/x/set.par2", "/x", null, ["/x/a.bin"], renameOnly: true);
        CollectionAssert.Contains(args, "-O");
        Assert.AreEqual(Path.GetFullPath("/x/a.bin"), args[^1]);
        Assert.AreEqual(Path.GetFullPath("/x/set.par2"), args[^2]);
    }
}

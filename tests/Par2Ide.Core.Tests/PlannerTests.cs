using Par2Ide.Core.Catalog;
using Par2Ide.Core.Engine;
using Par2Ide.Core.Indexing;
using Par2Ide.Core.Operations;
using Par2Ide.Core.Planning;

namespace Par2Ide.Core.Tests;

/// <summary>Planner rules on a synthetic index; no engine needed.</summary>
[TestClass]
public sealed class CreatePlannerTests
{
    private const long KB = 1024, MB = 1024 * KB, GB = 1024 * MB;

    private static RootIndex Index(params (string Path, long Size)[] files) => new()
    {
        RootPath = "/r",
        Files = files.ToDictionary(f => f.Path, f => new FsFile(f.Path, f.Size, DateTime.UtcNow)),
        Sets = [],
        Coverage = new Dictionary<string, IReadOnlyList<ParSet>>(),
        UnreadablePar2Files = [],
        Excluded = new HashSet<string>(),
    };

    private static CreatePlanner Planner(Func<string, bool>? exists = null) =>
        new(new RootConfig(), exists) { MemoryBudgetMB = 1024, Today = new DateTime(2026, 12, 6) };

    [TestMethod]
    public void Large_files_get_their_own_set_with_about_2000_blocks()
    {
        var plan = Planner().Plan(Index(("video/movie.mkv", 12 * GB), ("video/notes.txt", 2 * KB)));
        var movie = plan.Sets.Single(s => s.Par2Path == "video/movie.mkv.par2");
        Assert.AreEqual(PlannedStrategy.PerFile, movie.Strategy);
        Assert.IsTrue(movie.SourceBlocks is > 1900 and <= 2000, $"{movie.SourceBlocks} blocks");
        Assert.AreEqual(0, movie.BlockSize % 4);
        Assert.AreEqual(1024, movie.MemoryMB, "capped at the memory budget");
        // The lone small file becomes a per-file set too.
        Assert.AreEqual("video/notes.txt.par2", plan.Sets.Single(s => s.Par2Path != movie.Par2Path).Par2Path);
    }

    [TestMethod]
    public void Small_files_are_grouped_recursively_into_one_folder_set()
    {
        var plan = Planner().Plan(Index(
            ("photos/2017/a.jpg", 5 * MB), ("photos/2017/b.jpg", 5 * MB),
            ("photos/2018/c.jpg", 5 * MB), ("photos/2018/raw/d.cr3", 30 * MB)));
        var set = plan.Sets.Single();
        Assert.AreEqual(PlannedStrategy.PerFolder, set.Strategy);
        Assert.AreEqual("photos", set.BaseFolder);
        Assert.AreEqual("photos/photos.par2", set.Par2Path);
        Assert.AreEqual(4, set.Files.Count);
        Assert.AreEqual(4096, set.BlockSize);
    }

    [TestMethod]
    public void Cap_splits_subfolders_into_their_own_sets_and_keeps_block_limit()
    {
        var files = new List<(string, long)>();
        for (int i = 0; i < 30; i++) files.Add(($"lib/big/f{i:00}.bin", 300 * MB));   // 9 GB: over the cap alone
        for (int i = 0; i < 5; i++) files.Add(($"lib/small/s{i}.txt", 10 * KB));
        files.Add(("lib/readme.txt", 1 * KB));
        var plan = Planner().Plan(Index([.. files]));

        Assert.IsTrue(plan.Sets.All(s => s.DataBytes <= 8 * GB), "every folder set within 8 GB");
        Assert.IsTrue(plan.Sets.All(s => s.SourceBlocks <= CreatePlanner.MaxSourceBlocks));
        Assert.AreEqual(36, plan.FileCount, "every file planned once");
        Assert.AreEqual(36, plan.Sets.SelectMany(s => s.Files).Select(f => f.RelPath).Distinct().Count(), "no overlap");
        // lib/big is split into numbered parts.
        Assert.IsTrue(plan.Sets.Any(s => s.Par2Path == "lib/big/big.part1.par2"));
        Assert.IsTrue(plan.Sets.Any(s => s.Par2Path == "lib/big/big.part2.par2"));
        // The small subfolder is absorbed by lib together with readme.txt.
        Assert.IsTrue(plan.Sets.Any(s => s.BaseFolder == "lib" && s.Files.Any(f => f.RelPath == "lib/readme.txt")
                                         && s.Files.Any(f => f.RelPath == "lib/small/s0.txt")));
    }

    [TestMethod]
    public void Existing_names_get_a_date_suffix()
    {
        var plan = Planner(p => p == "docs/docs.par2").Plan(Index(("docs/a.txt", 1 * KB), ("docs/b.txt", 1 * KB)));
        Assert.AreEqual("docs/docs.2026-12-06.par2", plan.Sets.Single().Par2Path);
    }

    [TestMethod]
    public void Scope_and_excluded_and_covered_files_are_respected()
    {
        var index = Index(("a/x.txt", 1 * KB), ("a/y.txt", 1 * KB), ("b/z.txt", 1 * KB), ("a/Thumbs.db", 1 * KB));
        var covered = new ParSet
        {
            RecoverySetId = default, Par2Files = ["a/y.txt.par2"], BasePath = "a", Strategy = SetStrategy.PerFile,
            Members = [new SetMember(default, "y.txt", false, 1024, "a/y.txt", MemberStatus.Covered)],
        };
        index = new RootIndex
        {
            RootPath = index.RootPath, Files = index.Files, Sets = [covered], UnreadablePar2Files = [],
            Coverage = new Dictionary<string, IReadOnlyList<ParSet>> { ["a/y.txt"] = [covered] },
            Excluded = new HashSet<string> { "a/Thumbs.db" },
        };
        var plan = Planner().Plan(index, "a");
        CollectionAssert.AreEqual(new[] { "a/x.txt" }, plan.Sets.SelectMany(s => s.Files).Select(f => f.RelPath).ToArray());
    }

    [TestMethod]
    public void Modes_and_regroup()
    {
        var index = Index(("m/a.txt", 1 * KB), ("m/b.txt", 1 * KB), ("m/big.iso", 600 * MB));
        Assert.AreEqual(3, Planner().Plan(index, mode: PlanMode.PerFile).Sets.Count);
        Assert.AreEqual(1, Planner().Plan(index, mode: PlanMode.PerFolder).Sets.Count);

        var auto = Planner().Plan(index);
        Assert.AreEqual(2, auto.Sets.Count);
        var folder = auto.Sets.Single(s => s.Strategy == PlannedStrategy.PerFolder);
        var flipped = Planner().Regroup(auto, [folder], PlannedStrategy.PerFile);
        Assert.AreEqual(3, flipped.Sets.Count);
        Assert.IsTrue(flipped.Sets.Where(s => s.Files[0].RelPath != "m/big.iso").All(s => s.AutoStrategy == PlannedStrategy.PerFolder));
    }
}

/// <summary>Plan and create with the real engine, then index and verify the result.</summary>
[TestClass]
public sealed class CreateServiceTests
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
    public void Init()
    {
        _root = Path.Combine(Path.GetTempPath(), "par2ide-create-" + Guid.NewGuid().ToString("N")[..8]);
        var rnd = new Random(3);
        void Blob(string rel, int size)
        {
            var p = Path.Combine(_root, rel.Replace('/', Path.DirectorySeparatorChar));
            Directory.CreateDirectory(Path.GetDirectoryName(p)!);
            var b = new byte[size];
            rnd.NextBytes(b);
            File.WriteAllBytes(p, b);
        }
        Blob("video/movie.bin", 300_000);          // "large" with the test thresholds below
        Blob("photos/2017/a.jpg", 20_000);
        Blob("photos/2017/b.jpg", 20_000);
        Blob("photos/2018/c.jpg", 20_000);
        Blob("photos/café.txt", 3_000);
    }

    [TestCleanup]
    public void Clean() => Directory.Delete(_root, recursive: true);

    [TestMethod]
    public async Task Auto_plan_is_created_indexed_and_verifies()
    {
        using var paride = ParideFolder.Open(_root, new InMemoryCatalogStoreFactory());
        paride.UpdateConfig(paride.Config with { PerFileThresholdBytes = 100_000, FolderSetMaxBytes = 1_000_000 });
        var index = paride.Index();
        var planner = new CreatePlanner(paride.Config, rel => File.Exists(Path.Combine(_root, rel)));
        var plan = planner.Plan(index);

        CollectionAssert.AreEquivalent(new[] { "photos/photos.par2", "video/movie.bin.par2" },
            plan.Sets.Select(s => s.Par2Path).ToArray());

        var service = new CreateService(paride, _engine!);
        Assert.IsTrue(service.SpaceLeftAfter(plan) > 0);
        var created = await service.CreateAsync(plan);
        Assert.IsTrue(created.All(c => c.Success), string.Join("\n", created.Select(c => c.Problem + c.Engine.Output)));

        index = paride.Index();
        Assert.AreEqual(0, index.Uncovered.Count());
        Assert.AreEqual(SetStrategy.MultiFolder, index.Sets.Single(s => s.Par2Files[0] == "photos/photos.par2").Strategy);
        Assert.AreEqual(SetStrategy.PerFile, index.Sets.Single(s => s.Par2Files[0] == "video/movie.bin.par2").Strategy);
        Assert.IsTrue(index.Sets.All(s => s.Members.All(m => m.Status == MemberStatus.Covered)));
        Assert.AreEqual(2, paride.Log.ReadAll().Events.Count(e => e.Type == CatalogEventType.Created && e.SetId is not null));

        var verified = await new VerifyService(paride, _engine!).VerifyNodeAsync(index, "");
        Assert.IsTrue(verified.All(v => v.Record.Outcome == VerifyOutcome.Ok));
        Assert.AreEqual(Health.Intact, CoverageTree.Build(index, paride.HealthContext()).Health);
    }

    [TestMethod]
    public async Task Stale_plan_is_refused()
    {
        using var paride = ParideFolder.Open(_root, new InMemoryCatalogStoreFactory());
        var plan = new CreatePlanner(paride.Config).Plan(paride.Index(), "photos/2018");
        File.AppendAllText(Path.Combine(_root, "photos", "2018", "c.jpg"), "x");
        var result = (await new CreateService(paride, _engine!).CreateAsync(plan)).Single();
        Assert.IsFalse(result.Success);
        StringAssert.Contains(result.Problem!, "changed size");
        Assert.IsFalse(File.Exists(Path.Combine(_root, plan.Sets[0].Par2Path)));
    }
}

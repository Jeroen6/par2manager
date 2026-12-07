using Par2Manager.Core.Catalog;
using Par2Manager.Core.Engine;
using Par2Manager.Core.Indexing;
using Par2Manager.Core.Operations;
using Par2Manager.Core.Planning;

namespace Par2Manager.Core.Tests;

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

    private static string[] Paths(CreatePlan plan) => plan.Sets.Select(s => s.Par2Path).ToArray();

    private static string[] FilesOf(CreatePlan plan, string par2) =>
        plan.Sets.Single(s => s.Par2Path == par2).Files.Select(f => f.RelPath).ToArray();

    private static RootIndex Photos() => Index(
        ("photos/loose1.txt", 1 * KB), ("photos/loose2.txt", 1 * KB),
        ("photos/2017/a.jpg", 5 * MB), ("photos/2017/b.jpg", 5 * MB),
        ("photos/2018/c.jpg", 5 * MB), ("photos/2018/e.jpg", 5 * MB), ("photos/2018/video.mp4", 900 * MB),
        ("photos/2018/raw/d.cr3", 30 * MB), ("photos/2018/raw/f.cr3", 30 * MB));

    /// <summary>A series: ten season folders of large episodes, 132 GB each, with a small text file per season.</summary>
    private static RootIndex Series()
    {
        var files = new List<(string, long)>();
        for (int s = 1; s <= 10; s++)
        {
            var season = $"Series.S{s:00}.1080p";
            for (int e = 1; e <= 22; e++) files.Add(($"{season}/Series.S{s:00}E{e:00}.mkv", 6 * GB));
            files.Add(($"{season}/info.txt", 31));
        }
        return Index([.. files]);
    }

    [TestMethod]
    public void Defaults_are_per_folder_with_both_exceptions_ticked()
    {
        var o = PlanOptions.From(new RootConfig());
        Assert.AreEqual(new PlanOptions { Mode = PlanMode.PerFolder, ExceptLargeFiles = true, ExceptLargeFolders = true, SmallFoldersTogether = true }, o);
        var c = new RootConfig();
        Assert.AreEqual(16L << 30, c.LargeFileBytes);
        Assert.AreEqual(200L << 30, c.LargeFolderBytes);
        Assert.AreEqual(500L << 20, c.SmallFolderBytes);
    }

    [TestMethod]
    public void Per_folder_gives_every_folder_its_own_set_with_its_own_files()
    {
        var plan = Planner().Plan(Photos(), "photos");
        CollectionAssert.AreEquivalent(new[]
        {
            "photos/photos.par2", "photos/2017/2017.par2", "photos/2018/2018.par2", "photos/2018/raw/raw.par2",
        }, Paths(plan));
        CollectionAssert.AreEqual(new[] { "photos/2018/c.jpg", "photos/2018/e.jpg", "photos/2018/video.mp4" },
            FilesOf(plan, "photos/2018/2018.par2"), "own files only; raw/ has its own set");
        Assert.IsTrue(plan.Sets.All(s => s.Strategy == PlannedStrategy.PerFolder));
    }

    [TestMethod]
    public void Per_folder_except_large_files()
    {
        var index = Index(("Movies/Dune/Dune.REMUX.mkv", 60 * GB), ("Movies/Dune/en.srt", 90 * KB), ("Movies/Dune/poster.jpg", 2 * MB));
        var plan = Planner().Plan(index);
        CollectionAssert.AreEquivalent(new[] { "Movies/Dune/Dune.REMUX.mkv.par2", "Movies/Dune/Dune.par2" }, Paths(plan));
        Assert.AreEqual(2, FilesOf(plan, "Movies/Dune/Dune.par2").Length, "subtitles and poster stay together");

        var unticked = Planner().Plan(index, "", new PlanOptions { ExceptLargeFiles = false });
        Assert.AreEqual(3, unticked.Sets.Single().Files.Count);
    }

    [TestMethod]
    public void Per_folder_except_large_folders()
    {
        Assert.AreEqual(10, Planner().Plan(Series()).Sets.Count, "132 GB per season: under 200 GB, one set per season");
        var limit = new CreatePlanner(new RootConfig { LargeFolderBytes = 100L << 30 });
        Assert.AreEqual(230, limit.Plan(Series()).Sets.Count, "over 100 GB: a set per file");
        Assert.AreEqual(10, limit.Plan(Series(), "", new PlanOptions { ExceptLargeFolders = false }).Sets.Count, "unticked");
    }

    [TestMethod]
    public void One_set_per_season_folder_however_large()
    {
        var plan = Planner().Plan(Series());
        var s01 = plan.Sets.Single(s => s.BaseFolder.Contains(".S01."));
        Assert.AreEqual($"{s01.BaseFolder}/{s01.BaseFolder}.par2", s01.Par2Path);
        Assert.AreEqual(23, s01.Files.Count);
        Assert.IsTrue(s01.SourceBlocks is <= CreatePlanner.Par2MaxSourceBlocks and > 32_700, $"as many blocks as PAR2 allows: {s01.SourceBlocks}");
        Assert.IsTrue(s01.BlockSize is > 4 * MB and < 5 * MB, $"132 GB in 32,768 blocks: {s01.BlockSize}");
    }

    [TestMethod]
    public void Per_file_except_small_folders()
    {
        var plan = Planner().Plan(Photos(), "photos", PlanMode.PerFile);
        CollectionAssert.AreEquivalent(new[]
        {
            "photos/photos.par2", "photos/2017/2017.par2", "photos/2018/raw/raw.par2", // under 500 MB: one set each
            "photos/2018/c.jpg.par2", "photos/2018/e.jpg.par2", "photos/2018/video.mp4.par2", // 910 MB: per file
        }, Paths(plan));
        var unticked = Planner().Plan(Photos(), "photos", new PlanOptions { Mode = PlanMode.PerFile, SmallFoldersTogether = false });
        Assert.AreEqual(9, unticked.Sets.Count);
        Assert.IsTrue(unticked.Sets.All(s => s.Strategy == PlannedStrategy.PerFile));
    }

    [TestMethod]
    public void Per_file_sets_use_the_block_setting()
    {
        var planner = new CreatePlanner(new RootConfig { RedundancyPercent = 10, SourceBlocksPerFile = 2000 }) { MemoryBudgetMB = 1024 };
        var movie = planner.Plan(Index(("video/movie.mkv", 12 * GB)), "", PlanMode.PerFile).Sets.Single();
        Assert.AreEqual("video/movie.mkv.par2", movie.Par2Path);
        Assert.IsTrue(movie.SourceBlocks is > 1900 and <= 2000, $"{movie.SourceBlocks} blocks");
        Assert.AreEqual(1024, movie.MemoryMB, "1.2 GB of recovery data, capped at the memory budget");

        var defaults = Planner().Plan(Index(("video/movie.mkv", 12 * GB)), "", PlanMode.PerFile).Sets.Single();
        Assert.AreEqual(32_768, defaults.SourceBlocks);
        Assert.AreEqual(384 * KB, defaults.BlockSize);
        Assert.AreEqual(82, defaults.RecoveryBlocks, "0.25% of 32,768 rounded up");
        Assert.AreEqual(82 * 384 * KB + 2 * 32_768 * 20, defaults.ParityBytes, "recovery data + checksums in index and .vol file");
        Assert.AreEqual(95, defaults.MemoryMB, "31 MB of recovery data + 64 MB");
    }

    [TestMethod]
    public void Blocks_are_never_smaller_than_a_disk_sector()
    {
        var index = Index(("t/a.txt", 100), ("t/b.txt", 3 * KB), ("t/c.bin", 40 * KB));
        foreach (var mode in new[] { PlanMode.PerFolder, PlanMode.PerFile })
            foreach (var set in Planner().Plan(index, "", new PlanOptions { Mode = mode, SmallFoldersTogether = false }).Sets)
                Assert.IsTrue(set.BlockSize >= CreatePlanner.MinBlockSize, $"{mode} {set.Par2Path}: {set.BlockSize} bytes");
        Assert.AreEqual(4096, CreatePlanner.MinBlockSize);
    }

    [TestMethod]
    public void A_folder_over_the_block_limit_is_split_into_parts()
    {
        var files = Enumerable.Range(0, 33_000).Select(i => ($"many/f{i:00000}.txt", 1 * KB)).ToArray();
        var plan = Planner().Plan(Index(files));
        CollectionAssert.AreEqual(new[] { "many/many.part1.par2", "many/many.part2.par2" }, Paths(plan));
        Assert.IsTrue(plan.Sets.All(s => s.SourceBlocks <= CreatePlanner.Par2MaxSourceBlocks));
    }

    [TestMethod]
    public void A_folder_with_one_file_is_named_after_the_folder()
    {
        var index = Index(("folder1/file1", 50 * MB), ("folder2/file2.a", 50 * MB), ("folder2/file2.b", 50 * MB));
        CollectionAssert.AreEquivalent(new[] { "folder1/folder1.par2", "folder2/folder2.par2" }, Paths(Planner().Plan(index)));
        CollectionAssert.Contains(Paths(Planner().Plan(index, "", PlanMode.PerFile)), "folder1/file1.par2"); // per file: a lone file
    }

    [TestMethod]
    public void A_set_at_the_root_is_named_after_the_root_folder()
    {
        var files = Index(("a.txt", 1 * KB), ("b.txt", 1 * KB));
        RootIndex At(string root) => new()
        {
            RootPath = root, Files = files.Files, Sets = [], Coverage = files.Coverage,
            UnreadablePar2Files = [], Excluded = files.Excluded,
        };
        Assert.AreEqual("Series.par2", Planner().Plan(At(Path.Combine(Path.GetTempPath(), "Series"))).Sets.Single().Par2Path);
        Assert.AreEqual("root.par2", Planner().Plan(At(Path.GetPathRoot(Path.GetTempPath())!)).Sets.Single().Par2Path, "a drive has no name");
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
    public void Season_sets_get_enough_memory_for_one_pass_over_the_data()
    {
        var season = new CreatePlanner(new RootConfig()) { MemoryBudgetMB = 4096 }.Plan(Series()).Sets[0];
        long needed = season.BlockSize * (season.RecoveryBlocks + 2L + 24) / (1024 * 1024);
        Assert.IsTrue(season.MemoryMB >= needed, $"{season.MemoryMB} MB for {needed} MB: par2 would read the data twice");
        Assert.IsTrue(season.SinglePass);

        var tight = new CreatePlanner(new RootConfig()) { MemoryBudgetMB = 256 }.Plan(Series()).Sets[0];
        Assert.AreEqual(256, tight.MemoryMB);
        Assert.IsFalse(tight.SinglePass, "over the budget: two passes, and the plan knows it");
    }

    [TestMethod]
    public void Plan_carries_redundancy_and_recovery_files_from_the_settings()
    {
        var config = new RootConfig { RedundancyPercent = 3, RecoveryFileCount = 4, UniformRecoveryFiles = false };
        var plan = new CreatePlanner(config).Plan(Index(("d/a.bin", 100 * MB), ("d/b.bin", 100 * MB)));
        Assert.AreEqual(3, plan.RedundancyPercent);
        Assert.AreEqual(4, plan.RecoveryFileCount);
        Assert.IsFalse(plan.UniformRecoveryFiles);
        var set = plan.Sets.Single();
        Assert.AreEqual((int)Math.Ceiling(set.SourceBlocks * 0.03), set.RecoveryBlocks);
        Assert.AreEqual(0.25, new RootConfig().RedundancyPercent);
        Assert.AreEqual(1, Planner().Plan(Index(("x/a.bin", 400 * 4 * KB))).Sets.Single().RecoveryBlocks, "0.25% of 400 is exactly 1");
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
        _root = Path.Combine(Path.GetTempPath(), "par2manager-create-" + Guid.NewGuid().ToString("N")[..8]);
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
    public async Task Per_folder_plan_is_created_indexed_and_verifies()
    {
        using var catalog = CatalogFolder.Open(_root, new InMemoryCatalogStoreFactory());
        catalog.UpdateConfig(catalog.Config with { LargeFileBytes = 100_000 }); // movie.bin (300 KB) counts as large
        var index = catalog.Index();
        var planner = new CreatePlanner(catalog.Config, rel => File.Exists(Path.Combine(_root, rel)));
        var plan = planner.Plan(index);

        CollectionAssert.AreEquivalent(new[] { "photos/photos.par2", "photos/2017/2017.par2", "photos/2018/2018.par2", "video/movie.bin.par2" },
            plan.Sets.Select(s => s.Par2Path).ToArray());

        var service = new CreateService(catalog, _engine!);
        Assert.IsTrue(service.SpaceLeftAfter(plan) > 0);
        var created = await service.CreateAsync(plan);
        Assert.IsTrue(created.All(c => c.Success), string.Join("\n", created.Select(c => c.Problem + c.Engine.Output)));

        index = catalog.Index();
        Assert.AreEqual(0, index.Uncovered.Count());
        Assert.AreEqual(SetStrategy.PerFile, index.Sets.Single(s => s.Par2Files[0] == "video/movie.bin.par2").Strategy);
        Assert.IsTrue(index.Sets.All(s => s.Members.All(m => m.Status == MemberStatus.Covered)));
        Assert.AreEqual(4, catalog.Log.ReadAll().Events.Count(e => e.Type == CatalogEventType.Created && e.SetId is not null));

        var verified = await new VerifyService(catalog, _engine!).VerifyNodeAsync(index, "");
        Assert.IsTrue(verified.All(v => v.Record.Outcome == VerifyOutcome.Ok));
        Assert.AreEqual(Health.Intact, CoverageTree.Build(index, catalog.HealthContext()).Health);
    }

    [TestMethod]
    public async Task Recovery_file_count_is_passed_to_the_engine()
    {
        using var catalog = CatalogFolder.Open(_root, new InMemoryCatalogStoreFactory());
        catalog.UpdateConfig(catalog.Config with { RecoveryFileCount = 1 });
        var plan = new CreatePlanner(catalog.Config).Plan(catalog.Index(), "photos/2017");
        Assert.IsTrue((await new CreateService(catalog, _engine!).CreateAsync(plan)).All(c => c.Success));
        var par2Files = Directory.GetFiles(Path.Combine(_root, "photos", "2017"), "*.par2").Select(Path.GetFileName).Order().ToArray();
        Assert.AreEqual(2, par2Files.Length, string.Join(", ", par2Files)); // index + one recovery file
        Assert.AreEqual("2017.par2", par2Files[0]);
        StringAssert.StartsWith(par2Files[1], "2017.vol");
        var set = plan.Sets.Single();
        Assert.IsTrue(par2Files[1]!.EndsWith($"+{set.RecoveryBlocks}.par2"), $"exact recovery block count (-c): {par2Files[1]}");
    }

    [TestMethod]
    public async Task A_cancelled_create_leaves_no_par2_files()
    {
        var big = Path.Combine(_root, "video", "big.bin");
        var bytes = new byte[64 << 20];
        new Random(5).NextBytes(bytes);
        File.WriteAllBytes(big, bytes);
        using var catalog = CatalogFolder.Open(_root, new InMemoryCatalogStoreFactory());
        var plan = new CreatePlanner(catalog.Config with { RedundancyPercent = 20 }).Plan(catalog.Index(), "video/big.bin", PlanMode.PerFile);
        using var cts = new CancellationTokenSource();
        var progress = new Progress<Par2Progress>(_ => cts.Cancel()); // cancel at the first progress report
        try
        {
            await new CreateService(catalog, _engine!).CreateSetAsync(plan.Sets.Single(), plan, progress, cts.Token);
            Assert.Inconclusive("the engine finished before it could be cancelled");
        }
        catch (OperationCanceledException) { }
        Assert.AreEqual(0, Directory.GetFiles(Path.Combine(_root, "video"), "big.bin*.par2").Length);
    }

    [TestMethod]
    public async Task Stale_plan_is_refused()
    {
        using var catalog = CatalogFolder.Open(_root, new InMemoryCatalogStoreFactory());
        var plan = new CreatePlanner(catalog.Config).Plan(catalog.Index(), "photos/2018");
        File.AppendAllText(Path.Combine(_root, "photos", "2018", "c.jpg"), "x");
        var result = (await new CreateService(catalog, _engine!).CreateAsync(plan)).Single();
        Assert.IsFalse(result.Success);
        StringAssert.Contains(result.Problem!, "changed size");
        Assert.IsFalse(File.Exists(Path.Combine(_root, plan.Sets[0].Par2Path)));
    }
}

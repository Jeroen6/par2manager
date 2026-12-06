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
        var planner = new CreatePlanner(new RootConfig { RedundancyPercent = 10, SourceBlocksPerFile = 2000 }) { MemoryBudgetMB = 1024 };
        var plan = planner.Plan(Index(("video/movie.mkv", 12 * GB), ("video/notes.txt", 2 * KB)), "", PlanMode.PerFile);
        var movie = plan.Sets.Single(s => s.Par2Path == "video/movie.mkv.par2");
        Assert.AreEqual(PlannedStrategy.PerFile, movie.Strategy);
        Assert.IsTrue(movie.SourceBlocks is > 1900 and <= 2000, $"{movie.SourceBlocks} blocks");
        Assert.AreEqual(0, movie.BlockSize % 4);
        Assert.AreEqual(1024, movie.MemoryMB, "1.2 GB of recovery data, capped at the memory budget");
        Assert.AreEqual("video/notes.txt.par2", plan.Sets.Single(s => s.Par2Path != movie.Par2Path).Par2Path);
    }

    [TestMethod]
    public void Defaults_use_every_block_par2_allows_and_a_quarter_percent()
    {
        var movie = Planner().Plan(Index(("video/movie.mkv", 12 * GB))).Sets.Single();
        Assert.AreEqual(32_768, movie.SourceBlocks);
        Assert.AreEqual(384 * KB, movie.BlockSize);
        Assert.AreEqual(82, movie.RecoveryBlocks, "0.25% of 32,768 rounded up");
        Assert.AreEqual(1, movie.RecoveryFiles);
        Assert.AreEqual(82 * 384 * KB + 2 * 32_768 * 20, movie.ParityBytes, "recovery data + checksums in index and .vol file");
        Assert.AreEqual(95, movie.MemoryMB, "31 MB of recovery data + 64 MB");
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
    public void Auto_packs_small_folders_until_the_merge_target()
    {
        var files = new List<(string, long)>();
        foreach (var shoot in new[] { "a", "b", "c", "d", "e" })
            for (int i = 0; i < 4; i++) files.Add(($"photos/{shoot}/f{i}.jpg", 50 * MB)); // 200 MB per shoot
        var plan = Planner().Plan(Index([.. files]));
        // a+b+c reach 512 MB (600 MB); d+e (400 MB) stay below it and are what is left at the end.
        CollectionAssert.AreEquivalent(new[] { "photos/photos.part1.par2", "photos/photos.part2.par2" }, Paths(plan));
        Assert.AreEqual(12, FilesOf(plan, "photos/photos.part1.par2").Length);
        Assert.AreEqual(8, FilesOf(plan, "photos/photos.part2.par2").Length);
        Assert.IsTrue(plan.Sets.All(s => s.Files.GroupBy(f => f.RelPath.Split('/')[1]).All(g => g.Count() == 4)), "whole folders");
    }

    [TestMethod]
    public void Auto_keeps_a_folder_at_the_target_alone_with_its_small_subfolders()
    {
        var plan = Planner().Plan(Index(
            ("Movies/Alien/Alien.mkv", 4 * GB), ("Movies/Alien/Subs/en.srt", 80 * KB), ("Movies/Alien/Subs/nl.srt", 80 * KB),
            ("Movies/Heat/Heat.mkv", 5 * GB), ("Movies/Heat/poster.jpg", 300 * KB)));
        CollectionAssert.AreEquivalent(new[] { "Movies/Alien/Alien.par2", "Movies/Heat/Heat.par2" }, Paths(plan));
        Assert.AreEqual(3, FilesOf(plan, "Movies/Alien/Alien.par2").Length, "the movie with its Subs folder");
    }

    [TestMethod]
    public void Auto_gives_a_large_file_its_own_set_and_keeps_the_rest_of_the_folder_together()
    {
        var plan = Planner().Plan(Index(
            ("Movies/Dune/Dune.REMUX.mkv", 60 * GB), ("Movies/Dune/en.srt", 90 * KB), ("Movies/Dune/poster.jpg", 2 * MB),
            ("Movies/Dune/Extras/trailer.mkv", 300 * MB)));
        CollectionAssert.AreEquivalent(new[] { "Movies/Dune/Dune.REMUX.mkv.par2", "Movies/Dune/Dune.par2" }, Paths(plan));
        Assert.AreEqual(3, FilesOf(plan, "Movies/Dune/Dune.par2").Length, "subtitles, poster and the Extras folder");
    }

    [TestMethod]
    public void Auto_gives_a_folder_over_the_folder_limit_a_set_per_file()
    {
        var planner = new CreatePlanner(new RootConfig { PerFileFolderBytes = 20L << 30 });
        var plan = planner.Plan(Index(
            ("Show/S01/E01.mkv", 7 * GB), ("Show/S01/E02.mkv", 7 * GB), ("Show/S01/E03.mkv", 7 * GB), ("Show/S01/info.txt", 31),
            ("Show/S02/E01.mkv", 5 * GB), ("Show/S02/E02.mkv", 5 * GB)));
        CollectionAssert.AreEquivalent(new[]
        {
            "Show/S01/E01.mkv.par2", "Show/S01/E02.mkv.par2", "Show/S01/E03.mkv.par2", "Show/S01/info.txt.par2",
            "Show/S02/S02.par2", // 10 GB: within the folder limit, one set
        }, Paths(plan));
        Assert.IsTrue(plan.Sets.All(s => s.SourceBlocks <= CreatePlanner.Par2MaxSourceBlocks));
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

        var auto = Planner().Plan(index);
        var folder = auto.Sets.Single();
        Assert.AreEqual("m/m.par2", folder.Par2Path, "600 MB in one folder: one set");
        var flipped = Planner().Regroup(auto, [folder], PlannedStrategy.PerFile);
        Assert.AreEqual(3, flipped.Sets.Count);
        Assert.IsTrue(flipped.Sets.All(s => s.AutoStrategy == PlannedStrategy.PerFolder && s.Regrouped));
        var back = Planner().Regroup(flipped, flipped.Sets.ToList(), PlannedStrategy.PerFolder);
        Assert.AreEqual("m/m.par2", back.Sets.Single().Par2Path, "Folder: one set for the row");
    }

    private static string[] Paths(CreatePlan plan) => plan.Sets.Select(s => s.Par2Path).ToArray();

    private static string[] FilesOf(CreatePlan plan, string par2) =>
        plan.Sets.Single(s => s.Par2Path == par2).Files.Select(f => f.RelPath).ToArray();

    private static RootIndex Photos() => Index(
        ("photos/loose1.txt", 1 * KB), ("photos/loose2.txt", 1 * KB),
        ("photos/2017/a.jpg", 5 * MB), ("photos/2017/b.jpg", 5 * MB),
        ("photos/2018/c.jpg", 5 * MB), ("photos/2018/e.jpg", 5 * MB),
        ("photos/2018/raw/d.cr3", 30 * MB), ("photos/2018/raw/f.cr3", 30 * MB),
        ("photos/2018/video.mp4", 900 * MB));

    [TestMethod]
    public void Per_folder_gives_every_folder_its_own_set_without_merging()
    {
        var plan = Planner().Plan(Photos(), "photos", new PlanOptions { Mode = PlanMode.PerFolder });
        CollectionAssert.AreEquivalent(new[]
        {
            "photos/photos.par2", "photos/2017/2017.par2", "photos/2018/2018.par2", "photos/2018/raw/raw.par2",
        }, Paths(plan));
        CollectionAssert.AreEqual(new[] { "photos/2018/c.jpg", "photos/2018/e.jpg", "photos/2018/video.mp4" },
            FilesOf(plan, "photos/2018/2018.par2"), "own files only, the large video included: raw/ is not merged in");
    }

    [TestMethod]
    public void Per_subfolder_makes_one_set_per_subtree_plus_one_for_loose_files()
    {
        var plan = Planner().Plan(Photos(), "photos", new PlanOptions { Mode = PlanMode.PerSubfolder });
        CollectionAssert.AreEquivalent(new[] { "photos/photos.par2", "photos/2017/2017.par2", "photos/2018/2018.par2" }, Paths(plan));
        CollectionAssert.AreEqual(new[] { "photos/loose1.txt", "photos/loose2.txt" }, FilesOf(plan, "photos/photos.par2"));
        CollectionAssert.AreEqual(new[] { "photos/2018/c.jpg", "photos/2018/e.jpg", "photos/2018/raw/d.cr3", "photos/2018/raw/f.cr3", "photos/2018/video.mp4" },
            FilesOf(plan, "photos/2018/2018.par2"), "the whole subtree, raw/ and the large video included");
    }

    [TestMethod]
    public void Per_subfolder_depth_two_gives_one_set_per_album()
    {
        var index = Index(
            ("music/Artist A/Album 1/01.flac", 30 * MB), ("music/Artist A/Album 1/02.flac", 30 * MB),
            ("music/Artist A/Album 2/01.flac", 30 * MB), ("music/Artist A/Album 2/cd2/01.flac", 30 * MB),
            ("music/Artist B/Single/01.flac", 30 * MB), ("music/Artist B/Single/cover.jpg", 1 * MB),
            ("music/Artist B/bio.txt", 1 * KB), ("music/Artist B/photo.jpg", 1 * MB));
        var plan = Planner().Plan(index, "music", new PlanOptions { Mode = PlanMode.PerSubfolder, Depth = 2 });
        CollectionAssert.AreEquivalent(new[]
        {
            "music/Artist A/Album 1/Album 1.par2", "music/Artist A/Album 2/Album 2.par2",
            "music/Artist B/Single/Single.par2", "music/Artist B/Artist B.par2",
        }, Paths(plan));
        Assert.AreEqual(2, FilesOf(plan, "music/Artist A/Album 2/Album 2.par2").Length, "cd2 belongs to its album");
    }

    [TestMethod]
    public void Per_subfolder_set_lives_in_the_subfolder_even_when_its_files_are_deeper()
    {
        var index = Index(("p/project-1/src/a.cs", 1 * KB), ("p/project-1/src/b.cs", 1 * KB),
                          ("p/project-2/src/c.cs", 1 * KB), ("p/project-2/src/d.cs", 1 * KB));
        var plan = Planner().Plan(index, "p", new PlanOptions { Mode = PlanMode.PerSubfolder });
        CollectionAssert.AreEquivalent(new[] { "p/project-1/project-1.par2", "p/project-2/project-2.par2" }, Paths(plan));
        Assert.AreEqual("p/project-1", plan.Sets[0].BaseFolder);
    }

    /// <summary>A series: ten season folders of large episodes, 130 GB each.</summary>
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
    [DataRow(PlanMode.PerFolder, 1)]
    [DataRow(PlanMode.PerSubfolder, 1)]
    public void One_set_per_season_folder_however_large(PlanMode mode, int depth)
    {
        var plan = Planner().Plan(Series(), "", new PlanOptions { Mode = mode, Depth = depth });
        Assert.AreEqual(10, plan.Sets.Count, "the cap and the large-file split are for Auto only");
        var s01 = plan.Sets.Single(s => s.BaseFolder.Contains(".S01."));
        Assert.AreEqual($"{s01.BaseFolder}/{s01.BaseFolder}.par2", s01.Par2Path);
        Assert.AreEqual(23, s01.Files.Count);
        Assert.IsTrue(s01.SourceBlocks is <= CreatePlanner.Par2MaxSourceBlocks and > 32_700, $"as many blocks as PAR2 allows: {s01.SourceBlocks}");
        Assert.IsTrue(s01.BlockSize is > 4 * MB and < 5 * MB, $"132 GB in 32,768 blocks: {s01.BlockSize}");
        Assert.AreEqual((int)Math.Ceiling(s01.SourceBlocks * 0.0025), s01.RecoveryBlocks);
    }

    [TestMethod]
    public void Auto_keeps_each_season_together_under_the_folder_limit()
    {
        var plan = Planner().Plan(Series(), "");
        Assert.AreEqual(10, plan.Sets.Count, "132 GB per season, 6 GB episodes: one set per season");
        Assert.IsTrue(plan.Sets.All(s => s.Files.Count == 23));
        var perEpisode = new CreatePlanner(new RootConfig { PerFileFolderBytes = 100L << 30 }).Plan(Series(), "");
        Assert.AreEqual(230, perEpisode.Sets.Count, "over a 100 GB folder limit: every file its own set");
    }

    [TestMethod]
    public void Season_sets_get_enough_memory_for_one_pass_over_the_data()
    {
        var season = new CreatePlanner(new RootConfig()) { MemoryBudgetMB = 4096 }
            .Plan(Series(), "", new PlanOptions { Mode = PlanMode.PerFolder }).Sets[0];
        long needed = season.BlockSize * (season.RecoveryBlocks + 2L + 24) / (1024 * 1024);
        Assert.IsTrue(season.MemoryMB >= needed, $"{season.MemoryMB} MB for {needed} MB: par2 would read the data twice");
        Assert.IsTrue(season.SinglePass);

        var tight = new CreatePlanner(new RootConfig()) { MemoryBudgetMB = 256 }
            .Plan(Series(), "", new PlanOptions { Mode = PlanMode.PerFolder }).Sets[0];
        Assert.AreEqual(256, tight.MemoryMB);
        Assert.IsFalse(tight.SinglePass, "over the budget: two passes, and the plan knows it");
    }

    [TestMethod]
    public void Explicit_strategies_name_a_one_file_set_after_its_folder()
    {
        var index = Index(("folder1/file1", 50 * MB), ("folder2/file2.a", 50 * MB), ("folder2/file2.b", 50 * MB));
        CollectionAssert.AreEquivalent(new[] { "folder1/folder1.par2", "folder2/folder2.par2" },
            Paths(Planner().Plan(index, "", new PlanOptions { Mode = PlanMode.PerFolder })));
        CollectionAssert.Contains(Paths(Planner().Plan(index, "", new PlanOptions { Mode = PlanMode.PerSubfolder })), "folder1/folder1.par2");
        CollectionAssert.Contains(Paths(Planner().Plan(index, "folder1")), "folder1/file1.par2"); // Auto: a lone file is a per-file set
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
    public void Depth_zero_is_the_chosen_folder_as_one_set()
    {
        var plan = Planner().Plan(Photos(), "photos/2018", new PlanOptions { Mode = PlanMode.PerSubfolder, Depth = 0 });
        Assert.AreEqual("photos/2018/2018.par2", plan.Sets.Single().Par2Path);
        Assert.AreEqual(5, plan.Sets.Single().Files.Count);
    }

    private static RootIndex Video() => Index(
        ("Movies/Alien (1979)/Alien.mkv", 4 * GB), ("Movies/Alien (1979)/Alien.srt", 80 * KB),
        ("Movies/Heat (1995)/Heat.mkv", 5 * GB), ("Movies/Heat (1995)/poster.jpg", 300 * KB),
        ("Series/Dark/Season 1/E01.mkv", 2 * GB), ("Series/Dark/Season 1/E02.mkv", 2 * GB),
        ("Series/Dark/Season 2/E01.mkv", 2 * GB), ("Series/Dark/Season 2/subs/E01.srt", 60 * KB),
        ("Photos/a.jpg", 5 * MB), ("Photos/b.jpg", 5 * MB));

    private static readonly FolderRule[] VideoRules =
    [
        new("Movies", PlanMode.PerSubfolder, 1),
        new("Series", PlanMode.PerSubfolder, 2),
    ];

    [TestMethod]
    public void Folder_rules_group_per_movie_and_per_season_when_protecting_everything()
    {
        var planner = new CreatePlanner(new RootConfig { FolderRules = VideoRules }) { MemoryBudgetMB = 1024 };
        var plan = planner.Plan(Video(), "", planner.OptionsFor(""));
        CollectionAssert.AreEquivalent(new[]
        {
            "Movies/Alien (1979)/Alien (1979).par2", "Movies/Heat (1995)/Heat (1995).par2",
            "Series/Dark/Season 1/Season 1.par2", "Series/Dark/Season 2/Season 2.par2",
            "Photos/Photos.par2",
        }, Paths(plan));
        Assert.AreEqual(2, FilesOf(plan, "Movies/Alien (1979)/Alien (1979).par2").Length, "the movie with its subtitles");

        var perFile = new CreatePlanner(new RootConfig { FolderRules = [new("Movies", PlanMode.PerFile)] });
        CollectionAssert.Contains(Paths(perFile.Plan(Video(), "", perFile.OptionsFor(""))), "Movies/Alien (1979)/Alien.mkv.par2");
        CollectionAssert.Contains(Paths(perFile.Plan(Video(), "", perFile.OptionsFor("") with { FollowFolderRules = false })),
            "Movies/Alien (1979)/Alien (1979).par2"); // Auto again
    }

    [TestMethod]
    public void A_folder_under_a_rule_starts_from_that_rule()
    {
        var planner = new CreatePlanner(new RootConfig { FolderRules = VideoRules });
        Assert.AreEqual(new PlanOptions { Mode = PlanMode.PerSubfolder, Depth = 2 }, planner.OptionsFor("Series"));
        Assert.AreEqual(new PlanOptions { Mode = PlanMode.PerSubfolder, Depth = 1 }, planner.OptionsFor("Series/Dark"));
        Assert.AreEqual(new PlanOptions { Mode = PlanMode.PerSubfolder, Depth = 0 }, planner.OptionsFor("Series/Dark/Season 1"));
        Assert.AreEqual(PlanOptions.From(new RootConfig()), planner.OptionsFor("Photos"));

        var plan = planner.Plan(Video(), "Series/Dark", planner.OptionsFor("Series/Dark"));
        CollectionAssert.AreEquivalent(new[] { "Series/Dark/Season 1/Season 1.par2", "Series/Dark/Season 2/Season 2.par2" }, Paths(plan));
    }

    [TestMethod]
    public void Regroup_a_row_per_folder()
    {
        var auto = Planner().Plan(Photos(), "photos");
        CollectionAssert.AreEquivalent(new[] { "photos/photos.par2", "photos/2018/2018.par2" }, Paths(auto),
            "2018 (970 MB with raw/) reaches the target alone; 2017 and the loose files are packed together");
        var merged = auto.Sets.Single(s => s.Par2Path == "photos/photos.par2");
        var split = Planner().Regroup(auto, [merged], PlanMode.PerFolder);
        CollectionAssert.AreEquivalent(new[] { "photos/photos.par2", "photos/2017/2017.par2" },
            split.Sets.Where(s => s.Regrouped).Select(s => s.Par2Path).ToArray());
        Assert.AreEqual(auto.FileCount, split.FileCount);
        Assert.IsTrue(split.Sets.Where(s => s.Regrouped).All(s => s.AutoStrategy == PlannedStrategy.PerFolder));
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
        paride.UpdateConfig(paride.Config with { PerFileFolderBytes = 100_000 }); // video/ (300 KB) gets a set per file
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
    public async Task Recovery_file_count_is_passed_to_the_engine()
    {
        using var paride = ParideFolder.Open(_root, new InMemoryCatalogStoreFactory());
        paride.UpdateConfig(paride.Config with { RecoveryFileCount = 1 });
        var plan = new CreatePlanner(paride.Config).Plan(paride.Index(), "photos", PlanMode.Auto);
        Assert.IsTrue((await new CreateService(paride, _engine!).CreateAsync(plan)).All(c => c.Success));
        var par2Files = Directory.GetFiles(Path.Combine(_root, "photos"), "*.par2").Select(Path.GetFileName).Order().ToArray();
        Assert.AreEqual(2, par2Files.Length, string.Join(", ", par2Files)); // index + one recovery file
        Assert.AreEqual("photos.par2", par2Files[0]);
        StringAssert.StartsWith(par2Files[1], "photos.vol");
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
        using var paride = ParideFolder.Open(_root, new InMemoryCatalogStoreFactory());
        var plan = new CreatePlanner(paride.Config with { RedundancyPercent = 20 }).Plan(paride.Index(), "video/big.bin");
        using var cts = new CancellationTokenSource();
        var progress = new Progress<Par2Progress>(_ => cts.Cancel()); // cancel at the first progress report
        try
        {
            await new CreateService(paride, _engine!).CreateSetAsync(plan.Sets.Single(), plan, progress, cts.Token);
            Assert.Inconclusive("the engine finished before it could be cancelled");
        }
        catch (OperationCanceledException) { }
        Assert.AreEqual(0, Directory.GetFiles(Path.Combine(_root, "video"), "big.bin*.par2").Length);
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

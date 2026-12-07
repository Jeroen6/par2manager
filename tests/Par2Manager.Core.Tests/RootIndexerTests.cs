using Par2Manager.Core.Indexing;
using Par2Manager.Core.Tests.Fixtures;

namespace Par2Manager.Core.Tests;

[TestClass]
public sealed class RootIndexerTests
{
    private static FixtureRoot? _fx;
    private static RootIndex _index = null!;
    private static FolderNode _tree = null!;

    [ClassInitialize]
    public static void Setup(TestContext _)
    {
        var par2 = FixtureRoot.FindPar2();
        if (par2 is null) Assert.Inconclusive("par2 not found: install par2cmdline-turbo or set PAR2_EXE.");
        _fx = FixtureRoot.Create(par2);
        _index = RootIndexer.Index(_fx.Path);
        _tree = CoverageTree.Build(_index);
    }

    [ClassCleanup]
    public static void Cleanup() => _fx?.Dispose();

    private static ParSet SetByIndexFile(string rel) =>
        _index.Sets.Single(s => s.Par2Files[0] == rel);

    [TestMethod]
    [DataRow("video/movie.bin.par2", SetStrategy.PerFile)]
    [DataRow("photos/photos.par2", SetStrategy.PerFolder)]
    [DataRow("photos/a.jpg.par2", SetStrategy.PerFile)]
    [DataRow("music/music.par2", SetStrategy.MultiFolder)]
    [DataRow("docs/parity/docs.par2", SetStrategy.PerFolder)]
    public void Classifies_strategy(string indexFile, SetStrategy expected) =>
        Assert.AreEqual(expected, SetByIndexFile(indexFile).Strategy);

    [TestMethod]
    public void Empty_files_are_excluded_and_do_not_count_against_the_folder()
    {
        var root = Directory.CreateTempSubdirectory("catalog-empty-").FullName;
        try
        {
            Directory.CreateDirectory(Path.Combine(root, "a"));
            File.WriteAllBytes(Path.Combine(root, "a", "empty.txt"), []);
            File.WriteAllBytes(Path.Combine(root, "a", "Thumbs.db"), [1, 2, 3]);
            var index = RootIndexer.Index(root);
            var tree = CoverageTree.Build(index);

            Assert.IsTrue(index.Excluded.Contains("a/empty.txt"));
            Assert.AreEqual(0, tree.FileCount);
            Assert.AreEqual(0, tree.NoParityCount);
            Assert.IsFalse(tree.HasData);
            Assert.IsFalse(index.Uncovered.Any());
        }
        finally { Directory.Delete(root, true); }
    }

    [TestMethod]
    [DataRow("info.txt", "Videos/Show/info.txt", true)]
    [DataRow("INFO.TXT", "Videos/Show/info.txt", true)]
    [DataRow("*.nfo", "a/b/release.nfo", true)]
    [DataRow("*.nfo", "a/b/release.nfo.mkv", false)]
    [DataRow("Videos/*.txt", "Videos/readme.txt", true)]
    [DataRow("Videos/*/*.txt", "Videos/Show/info.txt", true)]
    [DataRow("Videos/*.txt", "Music/readme.txt", false)]
    [DataRow("Thumbs.db", "Thumbs.db.bak", false)]
    public void Exclusion_patterns(string pattern, string rel, bool excluded) =>
        Assert.AreEqual(excluded, RootIndexer.ExclusionMatcher([pattern])(rel));

    [TestMethod]
    public void Groups_index_and_volume_files_into_one_set()
    {
        var set = SetByIndexFile("video/movie.bin.par2");
        Assert.AreEqual(2, set.Par2Files.Count);
        Assert.IsTrue(set.Par2Files[1].StartsWith("video/movie.bin.vol", StringComparison.Ordinal));
        Assert.IsTrue(set.RecoveryBlocks > 0);
        Assert.AreEqual(4096, set.SliceSize);
    }

    [TestMethod]
    public void Multi_folder_names_resolve_into_subfolders()
    {
        var set = SetByIndexFile("music/music.par2");
        CollectionAssert.AreEquivalent(
            new[] { "music/A/x.mp3", "music/B/y.mp3", "music/B/z.mp3" },
            set.Members.Select(m => m.ResolvedRelPath).ToArray());
    }

    [TestMethod]
    public void Base_path_above_the_par2_file_is_found()
    {
        var set = SetByIndexFile("docs/parity/docs.par2");
        Assert.AreEqual("docs", set.BasePath);
        Assert.IsTrue(set.Members.All(m => m.Status == MemberStatus.Covered));
    }

    [TestMethod]
    public void Non_ascii_names_decode_without_fallback()
    {
        var set = SetByIndexFile("ünïcode/set.par2");
        CollectionAssert.AreEquivalent(new[] { "café.txt", "日本.txt" }, set.Members.Select(m => m.Name).ToArray());
        Assert.IsFalse(set.Members.Any(m => m.NameDecodedWithFallback));
        Assert.IsTrue(set.Members.All(m => m.Status == MemberStatus.Covered));
    }

    [TestMethod]
    public void Missing_member_is_reported_and_placed_in_the_tree()
    {
        var set = SetByIndexFile("gone/gone.par2");
        Assert.AreEqual(MemberStatus.Missing, set.Members.Single(m => m.Name == "lost.dat").Status);
        var gone = _tree.Folders["gone"];
        Assert.AreEqual(1, gone.MissingCount);
        Assert.AreEqual(Health.Gone, gone.Health);
        Assert.IsFalse(gone.Files.Single(f => f.RelPath == "gone/lost.dat").OnDisk);
    }

    [TestMethod]
    public void Size_change_and_later_mtime_are_detected()
    {
        Assert.AreEqual(MemberStatus.SizeMismatch, SetByIndexFile("changed/grown.dat.par2").Members[0].Status);
        Assert.AreEqual(MemberStatus.ModifiedAfterSet, SetByIndexFile("changed/touched.dat.par2").Members[0].Status);
        Assert.AreEqual(2, _tree.Folders["changed"].ChangedCount);
    }

    [TestMethod]
    public void Orphan_set_is_flagged()
    {
        Assert.IsTrue(SetByIndexFile("orphan/old.bin.par2").IsOrphan);
        Assert.AreEqual(1, _index.Sets.Count(s => s.IsOrphan));
    }

    [TestMethod]
    public void Overlap_is_counted_once_per_file()
    {
        Assert.AreEqual(2, _index.Coverage["photos/a.jpg"].Count);
        Assert.AreEqual(1, _tree.OverlapCount);
    }

    [TestMethod]
    public void Uncovered_excludes_excluded_names()
    {
        var uncovered = _index.Uncovered.Select(f => f.RelPath).ToArray();
        CollectionAssert.AreEquivalent(new[] { "loose/new.bin" }, uncovered);
        Assert.IsTrue(_index.Excluded.Contains("loose/Thumbs.db"));
    }

    [TestMethod]
    public void Catalog_folder_is_not_walked() =>
        Assert.IsFalse(_index.Files.Keys.Any(k => k.StartsWith(".par2manager/", StringComparison.Ordinal)));

    [TestMethod]
    public void Damaged_index_file_is_survived_using_volume_copies()
    {
        var set = SetByIndexFile("damaged/data.bin.par2");
        Assert.IsTrue(set.DamagedPackets > 0);
        Assert.IsTrue(set.HasMainPacket);
        Assert.AreEqual(MemberStatus.Covered, set.Members.Single().Status);
    }

    [TestMethod]
    public void Root_totals_add_up()
    {
        Assert.AreEqual(11, _index.Sets.Count);
        Assert.AreEqual(0, _index.UnreadablePar2Files.Count);
        Assert.AreEqual(18, _tree.FileCount);      // 19 data files minus Thumbs.db
        Assert.AreEqual(17, _tree.CoveredCount);   // all but loose/new.bin
        Assert.AreEqual(2, _tree.MissingCount);    // gone/lost.dat, orphan/old.bin
    }
}

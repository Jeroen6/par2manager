using Par2Manager.Core.Catalog;
using Par2Manager.Core.Indexing;
using Par2Manager.Core.Par2;
using Par2Manager.Core.Tests.Fixtures;

namespace Par2Manager.Core.Tests;

[TestClass]
public sealed class HealthTests
{
    private static FixtureRoot? _fx;
    private static RootIndex _index = null!;
    private static readonly DateTime Now = new(2026, 12, 5, 12, 0, 0, DateTimeKind.Utc);

    [ClassInitialize]
    public static void Setup(TestContext _)
    {
        var par2 = FixtureRoot.FindPar2();
        if (par2 is null) Assert.Inconclusive("par2 not found: install par2cmdline-turbo or set PAR2_EXE.");
        _fx = FixtureRoot.Create(par2);
        _index = RootIndexer.Index(_fx.Path);
    }

    [ClassCleanup]
    public static void Cleanup() => _fx?.Dispose();

    private static Par2Id Id(string indexFile) => _index.Sets.Single(s => s.Par2Files[0] == indexFile).RecoverySetId;

    private static FolderNode Tree(params VerifyRecord[] verifies) =>
        CoverageTree.Build(_index, new HealthContext(
            verifies.ToDictionary(v => v.SetId), Now, TimeSpan.FromDays(90)));

    private static VerifyRecord Ok(string indexFile, DateTime when) =>
        new(Id(indexFile), when, when, VerifyOutcome.Ok, 0, 10, []);

    private static FileNode File(FolderNode root, string rel)
    {
        var node = root;
        var parts = rel.Split('/');
        foreach (var p in parts[..^1]) node = node.Folders[p];
        return node.Files.Single(f => f.RelPath == rel);
    }

    [TestMethod]
    public void Without_verifies_covered_files_are_dirty()
    {
        var t = Tree();
        Assert.AreEqual(Health.Unverified, File(t, "video/movie.bin").Health);
        Assert.AreEqual(Health.NoParity, File(t, "loose/new.bin").Health);
        Assert.AreEqual(Health.Gone, File(t, "gone/lost.dat").Health);
        Assert.AreEqual(Health.Gone, t.Health, "worst state below the root");
    }

    [TestMethod]
    public void Recent_ok_verify_is_intact_and_old_one_is_overdue()
    {
        var t = Tree(Ok("video/movie.bin.par2", Now.AddDays(-3)), Ok("music/music.par2", Now.AddDays(-100)));
        Assert.AreEqual(Health.Intact, File(t, "video/movie.bin").Health);
        Assert.AreEqual(Health.Intact, t.Folders["video"].Health);
        Assert.AreEqual(Health.Overdue, File(t, "music/A/x.mp3").Health);
        Assert.AreEqual(3, t.Folders["music"].OverdueCount);
        Assert.AreEqual(Now.AddDays(-100), t.Folders["music"].OldestVerifiedUtc);
    }

    [TestMethod]
    public void Damage_is_per_file_and_one_sound_overlapping_set_is_enough()
    {
        var damaged = new VerifyRecord(Id("photos/photos.par2"), Now, Now, VerifyOutcome.Damaged, 2, 10, ["photos/b.jpg"]);
        var t = Tree(damaged, Ok("photos/a.jpg.par2", Now));
        Assert.AreEqual(Health.Damaged, File(t, "photos/b.jpg").Health);
        Assert.AreEqual(Now, File(t, "photos/b.jpg").LastVerifiedUtc, "a damaged file still has a verify date");
        Assert.AreEqual(0, t.Folders["photos"].NeverVerifiedCount);
        Assert.AreEqual(Health.Intact, File(t, "photos/c.jpg").Health); // same run checked c.jpg and found it sound
        Assert.AreEqual(Health.Intact, File(t, "photos/a.jpg").Health); // its own per-file set verified OK
        Assert.AreEqual(Health.Damaged, t.Folders["photos"].Health);
    }

    [TestMethod]
    public void Changed_file_is_dirty_even_after_an_ok_verify()
    {
        var t = Tree(Ok("changed/grown.dat.par2", Now));
        Assert.AreEqual(Health.Changed, File(t, "changed/grown.dat").Health);
    }

    [TestMethod]
    public void Severity_order_puts_damage_first()
    {
        Health[] order = [Health.Intact, Health.Unverified, Health.Overdue, Health.Changed, Health.NoParity, Health.Gone, Health.Damaged];
        CollectionAssert.AreEqual(order, Enum.GetValues<Health>().OrderBy(h => (int)h).ToArray());
        var damaged = new VerifyRecord(Id("photos/photos.par2"), Now, Now, VerifyOutcome.Damaged, 1, 10, ["photos/b.jpg"]);
        Assert.AreEqual(Health.Damaged, Tree(damaged).Health, "damage outranks a gone file elsewhere");
    }

    [TestMethod]
    public void Folder_with_only_par2_files_has_no_data()
    {
        var t = Tree();
        Assert.IsFalse(t.Folders["docs"].Folders["parity"].HasData);
        Assert.IsTrue(t.Folders["docs"].HasData);
    }

    [TestMethod]
    public void Folder_made_date_comes_from_covering_sets()
    {
        var t = Tree();
        Assert.IsNotNull(t.Folders["music"].Folders["A"].OldestSetCreatedUtc);
        Assert.AreEqual(new DateTime(2020, 1, 1, 0, 0, 0, DateTimeKind.Utc), t.Folders["changed"].OldestSetCreatedUtc);
    }
}

[TestClass]
public sealed class RelativeTimeTests
{
    private static readonly DateTime Now = new(2026, 12, 5, 12, 0, 0, DateTimeKind.Local);

    [TestMethod]
    [DataRow(0, "today")]
    [DataRow(1, "yesterday")]
    [DataRow(5, "5 days ago")]
    [DataRow(20, "2 weeks ago")]
    [DataRow(95, "3 months ago")]
    [DataRow(400, "13 months ago")]
    [DataRow(800, "2 years ago")]
    [DataRow(2600, "7 years ago")]
    public void Formats_days_ago(int days, string expected) =>
        Assert.AreEqual(expected, RelativeTime.Format(Now.AddDays(-days).ToUniversalTime(), Now.ToUniversalTime()));

    [TestMethod]
    public void Null_is_never() => Assert.AreEqual("never", RelativeTime.Format(null, DateTime.UtcNow));
}

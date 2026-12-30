using Par2Manager.Core.Catalog;

namespace Par2Manager.Core.Tests;

[TestClass]
public sealed class RecentRootsTests
{
    private static readonly DateTime Now = new(2026, 12, 30, 12, 0, 0, DateTimeKind.Utc);

    private static string[] Paths(IEnumerable<RecentRoot> roots) => [.. roots.Select(r => r.Path)];

    [TestMethod]
    public void OpeningARoot_PutsItOnTop_Once()
    {
        var roots = RecentRoots.Add([], "/a", Now.AddDays(-2));
        roots = RecentRoots.Add(roots, "/b", Now.AddDays(-1));
        roots = RecentRoots.Add(roots, "/a/", Now);

        CollectionAssert.AreEqual(new[] { "/a/", "/b" }, Paths(roots));
        Assert.AreEqual(Now, roots[0].OpenedUtc);
    }

    [TestMethod]
    public void TheOldestRootDropsOff_WhenTheListIsFull()
    {
        List<RecentRoot> roots = [];
        for (int i = 0; i <= RecentRoots.Max; i++) roots = RecentRoots.Add(roots, $"/r{i}", Now.AddDays(i));

        Assert.HasCount(RecentRoots.Max, roots);
        Assert.AreEqual($"/r{RecentRoots.Max}", roots[0].Path);
        Assert.DoesNotContain("/r0", Paths(roots));
    }

    [TestMethod]
    public void Remove_TakesOutOnlyThatRoot()
    {
        var roots = RecentRoots.Add(RecentRoots.Add([], "/a", Now), "/ab", Now);
        CollectionAssert.AreEqual(new[] { "/ab" }, Paths(RecentRoots.Remove(roots, "/a")));
    }

    [TestMethod]
    public void Case_MattersOnlyOutsideWindows() =>
        Assert.AreEqual(OperatingSystem.IsWindows(), RecentRoots.Same("/Archive", "/archive"));

    [TestMethod]
    public void ADriveRoot_IsItself()
    {
        if (!OperatingSystem.IsWindows()) return;
        Assert.IsTrue(RecentRoots.Same(@"E:\", @"e:\"));
        Assert.IsFalse(RecentRoots.Same(@"E:\", @"E:\Photos"));
    }
}

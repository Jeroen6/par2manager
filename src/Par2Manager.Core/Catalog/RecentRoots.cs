namespace Par2Manager.Core.Catalog;

/// <summary>A root that was opened before. Settable properties, for the settings file (see RootConfig).</summary>
public sealed record RecentRoot
{
    public string Path { get; set; } = "";

    /// <summary>When it was last opened; null when not known (settings of version 0.2 and older).</summary>
    public DateTime? OpenedUtc { get; set; }
}

/// <summary>The list of recently opened roots: newest first, each root once, at most <see cref="Max"/>.</summary>
public static class RecentRoots
{
    public const int Max = 10;

    /// <summary>The list after opening a root: it moves (or is added) to the top.</summary>
    public static List<RecentRoot> Add(IEnumerable<RecentRoot> roots, string path, DateTime openedUtc) =>
        [new RecentRoot { Path = path, OpenedUtc = openedUtc }, .. Remove(roots, path).Take(Max - 1)];

    public static List<RecentRoot> Remove(IEnumerable<RecentRoot> roots, string path) =>
        [.. roots.Where(r => !Same(r.Path, path))];

    /// <summary>The same folder, whatever its case (Windows) or a separator at its end.</summary>
    public static bool Same(string a, string b) =>
        string.Equals(Path.TrimEndingDirectorySeparator(a), Path.TrimEndingDirectorySeparator(b),
            OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal);
}

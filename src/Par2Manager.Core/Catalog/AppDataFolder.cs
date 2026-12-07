namespace Par2Manager.Core.Catalog;

/// <summary>
/// The app's per-user folder in local app data (settings.json, catalogs of read-only roots). Par2 Manager was called
/// Par2 IDE before; its folder (Par2Ide) is moved to the new name the first time it is needed.
/// </summary>
public static class AppDataFolder
{
    public const string Name = "Par2Manager";
    public const string LegacyName = "Par2Ide";

    private static readonly Lazy<string> Resolved = new(() =>
        Resolve(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData)));

    public static string Path => Resolved.Value;

    /// <summary>The folder under <paramref name="baseDir"/>; moves the old one when only that exists. When it cannot
    /// be moved (in use, no rights), the old folder is used as it is.</summary>
    public static string Resolve(string baseDir)
    {
        var current = System.IO.Path.Combine(baseDir, Name);
        var legacy = System.IO.Path.Combine(baseDir, LegacyName);
        if (Directory.Exists(current) || !Directory.Exists(legacy)) return current;
        try
        {
            Directory.Move(legacy, current);
            return current;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return legacy;
        }
    }
}

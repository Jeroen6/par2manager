namespace Par2Manager.Core.Catalog;

/// <summary>The app's per-user folder in local app data: settings.json, and the catalogs of read-only roots.</summary>
public static class AppDataFolder
{
    public const string Name = "Par2Manager";

    public static string Path { get; } = System.IO.Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), Name);
}

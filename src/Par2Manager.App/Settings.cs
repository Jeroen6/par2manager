using System.Text.Json;
using System.Text.Json.Serialization;
using Par2Manager.Core.Catalog;

namespace Par2Manager.App;

/// <summary>Per-user app settings in local app data (Par2Manager/settings.json). Settable properties, so a key missing
/// from the file keeps its default when read (see RootConfig).</summary>
public sealed record Settings
{
    /// <summary>Only read: version 0.2 and older kept one root here instead of <see cref="RecentRoots"/>.</summary>
    public string? LastRoot { get; set; }

    /// <summary>Roots opened before, newest first; the start page lists them.</summary>
    public List<RecentRoot>? RecentRoots { get; set; }

    public string? EnginePath { get; set; }

    /// <summary>Height of the jobs panel, as last dragged.</summary>
    public double JobsPanelHeight { get; set; } = 230;

    /// <summary>The recent roots, with the last root of an older version as the first entry.</summary>
    public IReadOnlyList<RecentRoot> Recent()
    {
        var roots = (RecentRoots ?? []).Where(r => !string.IsNullOrEmpty(r?.Path)).ToList();
        if (LastRoot is { Length: > 0 } last && !roots.Any(r => Core.Catalog.RecentRoots.Same(r.Path, last)))
            roots.Insert(0, new RecentRoot { Path = last });
        return roots;
    }

    public Settings WithOpened(string path) =>
        this with { LastRoot = null, RecentRoots = Core.Catalog.RecentRoots.Add(Recent(), path, DateTime.UtcNow) };

    public Settings WithoutRecent(string path) =>
        this with { LastRoot = null, RecentRoots = Core.Catalog.RecentRoots.Remove(Recent(), path) };

    private static string FilePath => Path.Combine(Core.Catalog.AppDataFolder.Path, "settings.json");

    public static Settings Load()
    {
        try { return File.Exists(FilePath) ? JsonSerializer.Deserialize(File.ReadAllText(FilePath), SettingsJson.Default.Settings) ?? new() : new(); }
        catch (Exception e) when (e is IOException or JsonException or UnauthorizedAccessException) { return new(); }
    }

    public void Save()
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(FilePath)!);
            File.WriteAllText(FilePath, JsonSerializer.Serialize(this, SettingsJson.Default.Settings));
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
    }
}

/// <summary>Source-generated JSON for settings.json (trim-safe), indented as before.</summary>
[JsonSourceGenerationOptions(WriteIndented = true)]
[JsonSerializable(typeof(Settings))]
internal sealed partial class SettingsJson : JsonSerializerContext;

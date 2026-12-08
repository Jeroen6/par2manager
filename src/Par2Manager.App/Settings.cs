using System.Text.Json;
using System.Text.Json.Serialization;

namespace Par2Manager.App;

/// <summary>Per-user app settings in local app data (Par2Manager/settings.json). Settable properties, so a key missing
/// from the file keeps its default when read (see RootConfig).</summary>
public sealed record Settings
{
    public string? LastRoot { get; set; }
    public string? EnginePath { get; set; }

    /// <summary>Height of the jobs panel, as last dragged.</summary>
    public double JobsPanelHeight { get; set; } = 230;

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

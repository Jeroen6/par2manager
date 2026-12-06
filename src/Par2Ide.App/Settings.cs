using System.Text.Json;

namespace Par2Ide.App;

/// <summary>Per-user app settings in local app data (Par2Ide/settings.json).</summary>
public sealed record Settings
{
    public string? LastRoot { get; init; }
    public string? EnginePath { get; init; }

    /// <summary>Height of the jobs panel, as last dragged.</summary>
    public double JobsPanelHeight { get; init; } = 230;

    private static string FilePath => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Par2Ide", "settings.json");

    public static Settings Load()
    {
        try { return File.Exists(FilePath) ? JsonSerializer.Deserialize<Settings>(File.ReadAllText(FilePath)) ?? new() : new(); }
        catch (Exception e) when (e is IOException or JsonException or UnauthorizedAccessException) { return new(); }
    }

    public void Save()
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(FilePath)!);
            File.WriteAllText(FilePath, JsonSerializer.Serialize(this, new JsonSerializerOptions { WriteIndented = true }));
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
    }
}

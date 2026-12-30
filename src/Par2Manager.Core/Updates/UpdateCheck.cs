using System.Text.Json;
using System.Text.Json.Serialization;

namespace Par2Manager.Core.Updates;

/// <summary>Where and how often to look for a new release: update.json, shipped next to the program. Settable
/// properties, so a key missing from the file keeps its default when read (see RootConfig).</summary>
public sealed record UpdateConfig
{
    /// <summary>Answers with JSON that has the newest version in <c>tag_name</c>, like GitHub's releases/latest.
    /// Empty: never check.</summary>
    public string CheckUrl { get; set; } = "";

    /// <summary>The page the icon opens.</summary>
    public string ReleasesUrl { get; set; } = "";

    /// <summary>Days between checks.</summary>
    public double EveryDays { get; set; } = 1;

    /// <summary>The page to open, when it is a web address.</summary>
    [JsonIgnore] public Uri? ReleasesPage => WebAddress(ReleasesUrl);

    /// <summary>The address to check, when it is a web address.</summary>
    [JsonIgnore] public Uri? CheckAddress => WebAddress(CheckUrl);

    private static Uri? WebAddress(string? url) =>
        Uri.TryCreate(url, UriKind.Absolute, out var uri) && (uri.Scheme == Uri.UriSchemeHttps || uri.Scheme == Uri.UriSchemeHttp)
            ? uri : null;
}

/// <summary>What the last check found, kept per user so most starts need no network.</summary>
public sealed record UpdateState
{
    /// <summary>The last attempt, also when it failed: a start without network does not make every start check.</summary>
    public DateTime? CheckedUtc { get; set; }

    /// <summary>The newest release known, without the leading "v".</summary>
    public string? Latest { get; set; }
}

/// <summary>
/// Looks for a newer release, at most once per <see cref="UpdateConfig.EveryDays"/>; in between it answers from the
/// last check. Never throws for a network, file or format problem: an update notice is not worth an error message.
/// </summary>
/// <param name="fetch">Reads the text at an address; throws <see cref="HttpRequestException"/> or times out when it cannot.</param>
public sealed class UpdateCheck(UpdateConfig config, string statePath, Func<Uri, CancellationToken, Task<string>> fetch)
{
    public const string ConfigName = "update.json";

    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(15);

    /// <summary>The config next to the program; one that cannot be read turns the check off.</summary>
    public static UpdateConfig LoadConfig(string path) => Read(path, UpdateJson.Default.UpdateConfig) ?? new();

    /// <summary>The version newer than the running one, or null when there is none (or none is known).</summary>
    public async Task<string?> NewerThanAsync(string currentVersion, DateTime utcNow, CancellationToken ct = default)
    {
        // 0.0.0 is a build without version information (source archive): everything would look newer.
        if (config.CheckAddress is not { } address || config.ReleasesPage is null
            || !TryParse(currentVersion, out var current, out _) || current == new Version(0, 0, 0)) return null;

        var state = Read(statePath, UpdateJson.Default.UpdateState) ?? new();
        if (IsDue(state.CheckedUtc, utcNow))
        {
            state = new UpdateState { CheckedUtc = utcNow, Latest = await FetchLatestAsync(address, ct) ?? state.Latest };
            Write(state);
        }
        return state.Latest is { } latest && IsNewer(latest, currentVersion) ? latest : null;
    }

    /// <summary>A last check in the future (the clock was wrong) does not hold up the next one.</summary>
    private bool IsDue(DateTime? checkedUtc, DateTime utcNow) =>
        checkedUtc is not { } last || last > utcNow || (utcNow - last).TotalDays >= config.EveryDays;

    /// <summary>True for a release newer than the running version. Pre-releases are never offered; the release of the
    /// pre-release that is running (0.3.0 for 0.3.0-5) is.</summary>
    internal static bool IsNewer(string latest, string current) =>
        TryParse(latest, out var l, out bool latestIsPre) && !latestIsPre
        && TryParse(current, out var c, out bool currentIsPre) && (l > c || (l == c && currentIsPre));

    /// <summary>Reads v1.2.3, 1.2.3-5 or 1.2.3-5+Branch.main.Sha.abc.</summary>
    private static bool TryParse(string text, out Version version, out bool isPreRelease)
    {
        var plain = text.Trim().TrimStart('v', 'V').Split('+')[0];
        int dash = plain.IndexOf('-');
        isPreRelease = dash >= 0;
        bool ok = Version.TryParse(isPreRelease ? plain[..dash] : plain, out var v);
        version = ok ? new Version(v!.Major, v.Minor, Math.Max(v.Build, 0)) : new Version(0, 0, 0);
        return ok;
    }

    private async Task<string?> FetchLatestAsync(Uri address, CancellationToken ct)
    {
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(ct);
        limit.CancelAfter(Timeout);
        try
        {
            var release = JsonSerializer.Deserialize(await fetch(address, limit.Token), UpdateJson.Default.LatestRelease);
            return release?.TagName is { } tag && TryParse(tag, out _, out _) ? tag.Trim().TrimStart('v', 'V') : null;
        }
        catch (Exception e) when (e is HttpRequestException or IOException or JsonException
                                  || (e is OperationCanceledException && !ct.IsCancellationRequested))
        {
            return null;
        }
    }

    private static T? Read<T>(string path, System.Text.Json.Serialization.Metadata.JsonTypeInfo<T> type) where T : class
    {
        try { return File.Exists(path) ? JsonSerializer.Deserialize(File.ReadAllText(path), type) : null; }
        catch (Exception e) when (e is IOException or JsonException or UnauthorizedAccessException) { return null; }
    }

    private void Write(UpdateState state)
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(statePath)!);
            File.WriteAllText(statePath, JsonSerializer.Serialize(state, UpdateJson.Default.UpdateState));
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
    }

    /// <summary>Reads an address over HTTP. GitHub refuses requests without a user agent.</summary>
    public static async Task<string> HttpFetchAsync(Uri address, CancellationToken ct)
    {
        using var http = new HttpClient { MaxResponseContentBufferSize = 1 << 20 };
        http.DefaultRequestHeaders.UserAgent.ParseAdd("Par2Manager");
        return await http.GetStringAsync(address, ct);
    }
}

/// <summary>The one field used of GitHub's answer.</summary>
internal sealed record LatestRelease
{
    [JsonPropertyName("tag_name")] public string? TagName { get; set; }
}

/// <summary>Source-generated JSON for update.json, the last check and the answer (trim-safe).</summary>
[JsonSourceGenerationOptions(WriteIndented = true, PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase,
    ReadCommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true)]
[JsonSerializable(typeof(UpdateConfig))]
[JsonSerializable(typeof(UpdateState))]
[JsonSerializable(typeof(LatestRelease))]
internal sealed partial class UpdateJson : JsonSerializerContext;

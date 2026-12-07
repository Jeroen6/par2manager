using Avalonia;
using Avalonia.Media;
using Avalonia.Media.Immutable;
using Avalonia.Styling;
using Par2Manager.Core.Indexing;

namespace Par2Manager.App;

/// <summary>
/// Colours drawn in code, one value for the light and one for the dark theme. Views use the named resources in
/// App.axaml instead. Dark values are lighter and a little less saturated, so strokes, dots and coloured text stay
/// readable on a dark background; health icons keep a white glyph, so their fills stay mid-tone.
/// </summary>
public static class ThemeColors
{
    /// <summary>The app's current theme (for view models; controls use their own ActualThemeVariant).</summary>
    public static bool IsDark => Application.Current?.ActualThemeVariant == ThemeVariant.Dark;

    public static bool IsDarkFor(StyledElement element) => element.ActualThemeVariant == ThemeVariant.Dark;

    private static readonly IBrush[] SetLight = Brushes(
        "#1565C0", "#2E7D32", "#C62828", "#8A5300", "#6A1B9A", "#00838F", "#AD1457", "#4E5B31", "#5D4037", "#283593");

    private static readonly IBrush[] SetDark = Brushes(
        "#64B5F6", "#81C784", "#EF7B7B", "#FFB74D", "#C78BD6", "#4DD0E1", "#F06292", "#C5D17A", "#BCAAA4", "#9FA8DA");

    /// <summary>The colour of the i-th par2 set in a plan or diagram.</summary>
    public static IBrush Set(int i, bool dark) { var p = dark ? SetDark : SetLight; return p[i % p.Length]; }

    private static readonly Dictionary<Health, (Color Light, Color Dark)> HealthColors = new()
    {
        [Health.Intact] = (Color.Parse("#2E7D32"), Color.Parse("#43A047")),
        [Health.Unverified] = (Color.Parse("#1565C0"), Color.Parse("#1E88E5")),
        [Health.Overdue] = (Color.Parse("#8A5300"), Color.Parse("#C27A0E")),
        [Health.Changed] = (Color.Parse("#AD1457"), Color.Parse("#D81B60")),
        [Health.NoParity] = (Color.Parse("#7B838E"), Color.Parse("#8C949E")),
        [Health.Gone] = (Color.Parse("#37474F"), Color.Parse("#90A4AE")),
        [Health.Damaged] = (Color.Parse("#C62828"), Color.Parse("#E53935")),
    };

    public static Color HealthColor(Health h, bool dark) => dark ? HealthColors[h].Dark : HealthColors[h].Light;

    // Named colours used by view models (job and repair states, plan tree).
    public static IBrush Accent => Pick("#0B6E75", "#4FC1C9");
    public static IBrush Ok => Pick("#2E7D32", "#81C784");
    public static IBrush Bad => Pick("#C62828", "#EF7B7B");
    public static IBrush Edit => Pick("#AD1457", "#F06292");
    public static IBrush Gone => Pick("#37474F", "#90A4AE");
    public static IBrush Subtle => Pick("#5F6773", "#9EA6B0");
    public static IBrush Faint => Pick("#6B7380", "#8C949E");
    public static IBrush Neutral => Pick("#8A929C", "#7D8692");

    private static readonly Dictionary<string, IBrush> Cache = new();

    /// <summary>The light or dark value, as a shared brush.</summary>
    public static IBrush Pick(string light, string dark) => Brush(IsDark ? dark : light);

    /// <summary>A shared brush for one colour.</summary>
    public static IBrush Brush(string hex)
    {
        lock (Cache)
            return Cache.TryGetValue(hex, out var b) ? b : Cache[hex] = new ImmutableSolidColorBrush(Color.Parse(hex));
    }

    private static IBrush[] Brushes(params string[] hex) =>
        hex.Select(h => (IBrush)new ImmutableSolidColorBrush(Color.Parse(h))).ToArray();
}

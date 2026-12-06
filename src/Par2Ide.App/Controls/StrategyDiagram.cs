using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Par2Ide.Core.Catalog;
using Par2Ide.Core.Indexing;
using Par2Ide.Core.Planning;

namespace Par2Ide.App.Controls;

/// <summary>
/// Shows what a strategy does: the real planner runs on a small example folder with the root's settings, and every
/// file is coloured by the set it ends up in. The legend lists the par2 files that would be written.
/// </summary>
public sealed class StrategyDiagram : Control
{
    public static readonly StyledProperty<PlanOptions?> OptionsProperty =
        AvaloniaProperty.Register<StrategyDiagram, PlanOptions?>(nameof(Options));

    public static readonly StyledProperty<RootConfig?> ConfigProperty =
        AvaloniaProperty.Register<StrategyDiagram, RootConfig?>(nameof(Config));

    static StrategyDiagram() => AffectsRender<StrategyDiagram>(OptionsProperty, ConfigProperty);

    public PlanOptions? Options { get => GetValue(OptionsProperty); set => SetValue(OptionsProperty, value); }
    public RootConfig? Config { get => GetValue(ConfigProperty); set => SetValue(ConfigProperty, value); }

    private const long KB = 1024, MB = 1024 * KB, GB = 1024 * MB;
    private const double Row = 17, Pad = 8, Chip = 9;

    /// <summary>The example: a folder with a loose file, a movie and a show with two seasons.</summary>
    private static readonly (string Path, long Size)[] Example =
    [
        ("readme.txt", 4 * KB),
        ("Movie (2021)/Movie.mkv", 4 * GB),
        ("Movie (2021)/Movie.srt", 80 * KB),
        ("Show/Season 1/E01.mkv", 2 * GB),
        ("Show/Season 1/E02.mkv", 2 * GB),
        ("Show/Season 1/E01.srt", 60 * KB),
        ("Show/Season 2/E01.mkv", 2 * GB),
        ("Show/Season 2/E02.mkv", 2 * GB),
    ];

    private static readonly IBrush[] Palette =
        ["#1565C0", "#2E7D32", "#C62828", "#8A5300", "#6A1B9A", "#00838F", "#AD1457", "#4E5B31", "#5D4037", "#283593"]
            .Select(c => (IBrush)new SolidColorBrush(Color.Parse(c))).ToArray();

    private static readonly IBrush Ink = new SolidColorBrush(Color.Parse("#2B3038"));
    private static readonly IBrush Muted = new SolidColorBrush(Color.Parse("#6B7380"));
    private static readonly IBrush Frame = new SolidColorBrush(Color.Parse("#E1E4E8"));
    private static readonly Typeface Ui = new(FontFamily.Default);
    private static readonly Typeface Mono = new("Cascadia Mono,Consolas,DejaVu Sans Mono,monospace");

    protected override Size MeasureOverride(Size availableSize)
    {
        var rows = Rows().Count;
        return new Size(double.IsInfinity(availableSize.Width) ? 560 : availableSize.Width, Pad * 2 + Row * (rows + 1));
    }

    public override void Render(DrawingContext context)
    {
        context.DrawRectangle(Brushes.White, new Pen(Frame, 1), new Rect(Bounds.Size).Deflate(0.5), 6, 6);
        if (Options is not { } options || Config is not { } config) return;

        var plan = Plan(config, options);
        var colour = new Dictionary<string, IBrush>(StringComparer.Ordinal);
        for (int i = 0; i < plan.Sets.Count; i++)
            foreach (var f in plan.Sets[i].Files) colour[f.RelPath] = Palette[i % Palette.Length];

        double treeWidth = Math.Min(270, Bounds.Width * 0.48);
        double y = Pad;
        Text(context, "Example folder", Pad, y, 11, Muted, Ui);
        Text(context, $"{plan.Sets.Count} set{(plan.Sets.Count == 1 ? "" : "s")} written", treeWidth + Pad, y, 11, Muted, Ui);
        y += Row;

        foreach (var (depth, name, rel, size) in Rows())
        {
            double x = Pad + depth * 14;
            if (rel is null)
                Text(context, name + "/", x, y, 12, Ink, Ui, FontWeight.SemiBold);
            else
            {
                var brush = colour.GetValueOrDefault(rel, Muted);
                context.DrawRectangle(brush, null, new Rect(x, y + 4, Chip, Chip), 2, 2);
                Text(context, name, x + Chip + 5, y, 12, Ink, Mono);
                Text(context, Size(size), treeWidth - 50, y, 11, Muted, Ui);
            }
            y += Row;
        }

        // Legend: one line per set, in the set's colour, with where its par2 file goes.
        double ly = Pad + Row;
        for (int i = 0; i < plan.Sets.Count && ly < Bounds.Height - Row; i++, ly += Row)
        {
            var set = plan.Sets[i];
            var brush = Palette[i % Palette.Length];
            context.DrawRectangle(brush, null, new Rect(treeWidth + Pad, ly + 4, Chip, Chip), 2, 2);
            var label = $"{set.Par2Path}  ·  {set.Files.Count} file{(set.Files.Count == 1 ? "" : "s")}";
            Text(context, label, treeWidth + Pad + Chip + 6, ly, 11.5, brush, Mono, maxWidth: Bounds.Width - treeWidth - Pad * 2 - Chip - 6);
        }
    }

    private static CreatePlan Plan(RootConfig config, PlanOptions options)
    {
        var index = new RootIndex
        {
            RootPath = "",
            Files = Example.ToDictionary(f => f.Path, f => new FsFile(f.Path, f.Size, DateTime.UnixEpoch)),
            Sets = [],
            Coverage = new Dictionary<string, IReadOnlyList<ParSet>>(),
            UnreadablePar2Files = [],
            Excluded = new HashSet<string>(),
        };
        // Folder rules of the real root do not apply to the example.
        return new CreatePlanner(config with { FolderRules = [] }) { MemoryBudgetMB = 1024 }
            .Plan(index, "", options with { FollowFolderRules = false });
    }

    /// <summary>The example as tree rows: folders (rel = null) followed by their files.</summary>
    private static List<(int Depth, string Name, string? Rel, long Size)> Rows()
    {
        var rows = new List<(int, string, string?, long)>();
        var seen = new HashSet<string>();
        foreach (var (path, size) in Example)
        {
            var parts = path.Split('/');
            for (int d = 0; d < parts.Length - 1; d++)
            {
                var folder = string.Join('/', parts[..(d + 1)]);
                if (seen.Add(folder)) rows.Add((d, parts[d], null, 0));
            }
            rows.Add((parts.Length - 1, parts[^1], path, size));
        }
        return rows;
    }

    private static string Size(long b) => b >= GB ? $"{b / (double)GB:0.#} GB" : b >= MB ? $"{b / (double)MB:0} MB" : $"{b / (double)KB:0} KB";

    private static void Text(DrawingContext context, string text, double x, double y, double size, IBrush brush, Typeface face,
        FontWeight weight = FontWeight.Normal, double maxWidth = double.PositiveInfinity)
    {
        var ft = new FormattedText(text, CultureInfo.CurrentUICulture, FlowDirection.LeftToRight,
            new Typeface(face.FontFamily, FontStyle.Normal, weight), size, brush)
        {
            MaxTextWidth = maxWidth > 0 ? maxWidth : double.PositiveInfinity,
            MaxLineCount = 1,
            Trimming = TextTrimming.CharacterEllipsis,
        };
        context.DrawText(ft, new Point(x, y + (Row - ft.Height) / 2));
    }
}

using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Par2Manager.Core.Catalog;
using Par2Manager.Core.Indexing;
using Par2Manager.Core.Planning;

namespace Par2Manager.App.Controls;

/// <summary>
/// Shows what a strategy does: the real planner runs on a small example tree with the root's settings, drawn as a
/// skeleton file list (placeholder bars, no names; only the exception cases carry a size label). The par2 files it would write appear where they would be
/// written — after the file for a per-file set, at the end of the folder for a folder set — in the colour of the
/// files they cover.
/// </summary>
public sealed class StrategyDiagram : Control
{
    public static readonly StyledProperty<PlanOptions?> OptionsProperty =
        AvaloniaProperty.Register<StrategyDiagram, PlanOptions?>(nameof(Options));

    public static readonly StyledProperty<RootConfig?> ConfigProperty =
        AvaloniaProperty.Register<StrategyDiagram, RootConfig?>(nameof(Config));

    static StrategyDiagram()
    {
        AffectsMeasure<StrategyDiagram>(OptionsProperty, ConfigProperty);
        AffectsRender<StrategyDiagram>(OptionsProperty, ConfigProperty);
    }

    /// <summary>Set colours are chosen when the example is laid out, so a theme change lays it out again.</summary>
    public StrategyDiagram() => ActualThemeVariantChanged += (_, _) => { InvalidateMeasure(); InvalidateVisual(); };

    public PlanOptions? Options { get => GetValue(OptionsProperty); set => SetValue(OptionsProperty, value); }
    public RootConfig? Config { get => GetValue(ConfigProperty); set => SetValue(ConfigProperty, value); }

    private const double RowHeight = 19, Pad = 10, Indent = 16;

    private const long MB = 1L << 20, GB = 1L << 30;

    /// <summary>
    /// The example: a small folder (folder1), a folder with a large file (folder2), an ordinary folder (folder2.1) and
    /// a large folder of files that are not large on their own (folder2.2). Planned with fixed limits (16 GB files,
    /// 40 GB folders, 500 MB small folders) so every tickbox shows its effect in a few rows; the strategy and the
    /// tickboxes come from the dialog.
    /// </summary>
    private static readonly (string Path, long Size)[] Example =
    [
        ("folder1/file1.a", 100 * MB),
        ("folder1/file1.b", 100 * MB),
        ("folder2/file2.a", 20 * GB),
        ("folder2/file2.b", 300 * MB),
        ("folder2/folder2.1/file2.1.a", 2 * GB),
        ("folder2/folder2.1/file2.1.b", 2 * GB),
        ("folder2/folder2.2/file2.2.a", 15 * GB),
        ("folder2/folder2.2/file2.2.b", 15 * GB),
        ("folder2/folder2.2/file2.2.c", 15 * GB),
    ];

    private static RootConfig ExampleLimits(RootConfig c) =>
        c with { LargeFileBytes = 16 * GB, LargeFolderBytes = 40 * GB, SmallFolderBytes = 500 * MB };

    // Light / dark: the diagram's frame, guides and placeholder bars.
    private bool Dark => ThemeColors.IsDarkFor(this);
    private IBrush Two(string light, string dark) => ThemeColors.Brush(Dark ? dark : light);
    private IBrush Paper => Two("#FFFFFF", "#22252A");
    private IPen Guide => new Pen(Two("#E3E6EA", "#33383F"), 1);
    private IBrush Frame => Two("#E1E4E8", "#363B43");
    private IBrush TagInk => Two("#5F6773", "#9EA6B0");
    private IBrush FolderBar => Two("#B9C0C9", "#4E555F");
    private IBrush FolderInk => Two("#9AA3AE", "#7D8692");
    private IBrush FileBar => Two("#DDE1E6", "#3A3F47");

    private enum Kind { Folder, File, Par2 }

    /// <param name="Width">Length of the placeholder bar (stands in for the name).</param>
    /// <param name="Covers">Par2 rows: files the set covers, drawn as dots.</param>
    /// <param name="Tag">A size label on the example's exception cases ("≥ 16 GB"), from the dialog's limits.</param>
    private sealed record Line(int Depth, Kind Kind, double Width, IBrush? Brush, int Covers = 0, string? Tag = null);

    /// <summary>A stable, name-like bar length for each example name.</summary>
    private static double BarWidth(string name) => 34 + (name.Length * 37 % 41) + name.Length * 3;

    private List<Line> _lines = [];

    protected override Size MeasureOverride(Size availableSize)
    {
        Build();
        double width = double.IsInfinity(availableSize.Width) ? 300 : availableSize.Width;
        return new Size(width, Pad * 2 + RowHeight * _lines.Count);
    }

    /// <summary>
    /// A skeleton of a file list: no names, only placeholder bars, so the eye goes to the coloured par2 rows.
    /// Folder = glyph + dark bar; file = dot in its set's colour + light bar; par2 = tinted band with a shield, a bar
    /// in the set's colour and one dot per file it covers.
    /// </summary>
    public override void Render(DrawingContext context)
    {
        context.DrawRectangle(Paper, new Pen(Frame, 1), new Rect(Bounds.Size).Deflate(0.5), 6, 6);
        for (int i = 0; i < _lines.Count; i++)
        {
            var line = _lines[i];
            double y = Pad + RowHeight * i, mid = y + RowHeight / 2;
            double x = Pad + line.Depth * Indent;

            for (int d = 1; d <= line.Depth; d++)
            {
                double gx = Pad + (d - 1) * Indent + 4;
                context.DrawLine(Guide, new Point(gx, y), new Point(gx, y + RowHeight));
                if (d == line.Depth) context.DrawLine(Guide, new Point(gx, mid), new Point(x - 3, mid));
            }

            switch (line.Kind)
            {
                case Kind.Folder:
                    context.DrawGeometry(FolderInk, null, FolderGlyph(x, mid));
                    context.DrawRectangle(FolderBar, null, new Rect(x + 17, mid - 4.5, line.Width, 9), 4.5, 4.5);
                    DrawTag(context, line.Tag, x + 17 + line.Width + 8, mid);
                    break;
                case Kind.File:
                    context.DrawEllipse(line.Brush, null, new Point(x + 4, mid), 4, 4);
                    context.DrawRectangle(FileBar, null, new Rect(x + 13, mid - 3.5, line.Width, 7), 3.5, 3.5);
                    DrawTag(context, line.Tag, x + 13 + line.Width + 8, mid);
                    break;
                case Kind.Par2:
                    var c = ((ISolidColorBrush)line.Brush!).Color;
                    context.DrawRectangle(new SolidColorBrush(c, Dark ? 0.16 : 0.10), null,
                        new Rect(x - 2, y + 1, Math.Max(0, Bounds.Width - x - Pad + 2), RowHeight - 2), 4, 4);
                    Shield(context, x + 6, mid, line.Brush!);
                    context.DrawRectangle(line.Brush, null, new Rect(x + 18, mid - 3.5, line.Width, 7), 3.5, 3.5);
                    for (int k = 0; k < line.Covers; k++)
                        context.DrawEllipse(line.Brush, null, new Point(x + line.Width + 30 + k * 9, mid), 2.6, 2.6);
                    break;
            }
        }
    }


    /// <summary>The size label: the only text in the diagram, so the exceptions can be told apart.</summary>
    private void DrawTag(DrawingContext context, string? tag, double x, double mid)
    {
        if (tag is null) return;
        var ft = new FormattedText(tag, System.Globalization.CultureInfo.CurrentUICulture, FlowDirection.LeftToRight,
            new Typeface(FontFamily.Default, FontStyle.Normal, FontWeight.SemiBold), 11, TagInk);
        context.DrawText(ft, new Point(x, mid - ft.Height / 2));
    }

    private static string Size(long b) =>
        b >= GB ? $"{b / (double)GB:0.#} GB" : $"{b / (double)MB:0} MB";


    private static Geometry FolderGlyph(double x, double mid) =>
        Geometry.Parse(FormattableString.Invariant($"M{x},{mid - 5} h5 l2,2 h7 v8 h-14 z"));

    private void Shield(DrawingContext context, double cx, double cy, IBrush fill)
    {
        using var _ = context.PushTransform(Matrix.CreateTranslation(cx, cy));
        context.DrawGeometry(fill, null, ShieldShape);
        // Dark theme: the set colours are light, so the + is drawn in the background colour.
        context.DrawGeometry(null, new Pen(Two("#FFFFFF", "#1A1C20"), 1.6, lineCap: PenLineCap.Round), ShieldPlus);
    }

    private static readonly Geometry ShieldShape = Geometry.Parse("M0,-7 L6,-4.8 L6,0.4 C6,4.3 3,6.4 0,7.7 C-3,6.4 -6,4.3 -6,0.4 L-6,-4.8 Z");
    private static readonly Geometry ShieldPlus = Geometry.Parse("M0,-3.4 V3.4 M-3.4,0 H3.4");

    /// <summary>Plans the example and lays it out as tree lines with the par2 files in place.</summary>
    private void Build()
    {
        _lines = [];
        if (Options is not { } options || Config is not { } config) return;
        var example = Example;
        var index = new RootIndex
        {
            RootPath = "root",
            Files = example.ToDictionary(f => f.Path, f => new FsFile(f.Path, f.Size, DateTime.UnixEpoch)),
            Sets = [],
            Coverage = new Dictionary<string, IReadOnlyList<ParSet>>(),
            UnreadablePar2Files = [],
            Excluded = new HashSet<string>(),
        };
        var plan = new CreatePlanner(ExampleLimits(config)) { MemoryBudgetMB = 1024 }.Plan(index, "", options);

        var brushOf = new Dictionary<PlannedSet, IBrush>();
        for (int i = 0; i < plan.Sets.Count; i++) brushOf[plan.Sets[i]] = ThemeColors.Set(i, Dark);
        var setOf = plan.Sets.SelectMany(s => s.Files.Select(f => (f.RelPath, Set: s))).ToDictionary(x => x.RelPath, x => x.Set);

        // Labels from the dialog's limits on the cases that trigger an exception.
        var tags = new Dictionary<string, string>
        {
            ["folder1"] = $"< {Size(config.SmallFolderBytes)}",
            ["folder2/file2.a"] = $"≥ {Size(config.LargeFileBytes)}",
            ["folder2/folder2.2"] = $"≥ {Size(config.LargeFolderBytes)}",
        };
        _lines.Add(new Line(0, Kind.Folder, BarWidth("root"), null));
        Folder("", 1);

        void Folder(string folder, int depth)
        {
            string Prefix(string p) => folder.Length == 0 ? p : folder + "/" + p;
            var entries = example.Select(f => f.Path).Where(p => folder.Length == 0 || p.StartsWith(folder + "/", StringComparison.Ordinal))
                .Select(p => folder.Length == 0 ? p : p[(folder.Length + 1)..]).ToList();

            foreach (var file in entries.Where(e => !e.Contains('/')))
            {
                var rel = Prefix(file);
                var set = setOf[rel];
                _lines.Add(new Line(depth, Kind.File, BarWidth(file), brushOf[set], Tag: tags.GetValueOrDefault(rel)));
                if (set.Strategy == PlannedStrategy.PerFile)
                    _lines.Add(new Line(depth, Kind.Par2, BarWidth(file) + 14, brushOf[set], 1));
            }
            foreach (var sub in entries.Where(e => e.Contains('/')).Select(e => e[..e.IndexOf('/')]).Distinct())
            {
                _lines.Add(new Line(depth, Kind.Folder, BarWidth(sub), null, Tag: tags.GetValueOrDefault(Prefix(sub))));
                Folder(Prefix(sub), depth + 1);
            }
            // Folder sets written here: at the end of the folder.
            foreach (var set in plan.Sets.Where(s => s.Strategy == PlannedStrategy.PerFolder && s.BaseFolder == folder))
                _lines.Add(new Line(depth, Kind.Par2, BarWidth(folder.Length == 0 ? "root" : RootIndexer.FileName(folder)) + 14,
                    brushOf[set], set.Files.Count));
        }
    }
}

using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Par2Ide.Core.Catalog;
using Par2Ide.Core.Indexing;
using Par2Ide.Core.Planning;

namespace Par2Ide.App.Controls;

/// <summary>
/// Shows what a strategy does: the real planner runs on a small example tree with the root's settings, and the par2
/// files it would write appear in the tree where they would be written — after the file for a per-file set, at the
/// end of the folder for a folder set. A file's dot and its par2 file share a colour.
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

    public PlanOptions? Options { get => GetValue(OptionsProperty); set => SetValue(OptionsProperty, value); }
    public RootConfig? Config { get => GetValue(ConfigProperty); set => SetValue(ConfigProperty, value); }

    private const double RowHeight = 17, Pad = 10, Indent = 16, Dot = 8;

    /// <summary>
    /// The example tree, sized from the root's Auto limits so each rule shows: file1 is just over the merge target
    /// (a set of its own), file2 is over the per-file limit (a set per file), the subfolders are small (packed).
    /// </summary>
    private static (string Path, long Size)[] Example(RootConfig c) =>
    [
        ("folder1/file1", c.MergeTargetBytes + c.MergeTargetBytes / 4),
        ("folder2/file2", c.PerFileFolderBytes + c.PerFileFolderBytes / 4),
        ("folder2/folder2.1/file2.1.a", c.MergeTargetBytes / 10),
        ("folder2/folder2.1/file2.1.b", c.MergeTargetBytes / 10),
        ("folder2/folder2.2/file2.2.a", c.MergeTargetBytes / 10),
        ("folder2/folder2.2/file2.2.b", c.MergeTargetBytes / 10),
    ];

    private static readonly IBrush[] Palette =
        new[] { "#1565C0", "#2E7D32", "#C62828", "#8A5300", "#6A1B9A", "#00838F", "#AD1457", "#4E5B31", "#5D4037", "#283593" }
            .Select(c => (IBrush)new SolidColorBrush(Color.Parse(c))).ToArray();

    private static readonly IBrush Ink = new SolidColorBrush(Color.Parse("#2B3038"));
    private static readonly IBrush Muted = new SolidColorBrush(Color.Parse("#7B838E"));
    private static readonly IPen Guide = new Pen(new SolidColorBrush(Color.Parse("#DADDE2")), 1);
    private static readonly IBrush Frame = new SolidColorBrush(Color.Parse("#E1E4E8"));
    private static readonly Typeface Mono = new("Cascadia Mono,Consolas,DejaVu Sans Mono,monospace");
    private static readonly Typeface Ui = new(FontFamily.Default);

    private enum Kind { Folder, File, Par2 }

    private sealed record Line(int Depth, Kind Kind, string Text, IBrush? Brush, string? Note);

    private List<Line> _lines = [];
    private int _setCount;

    protected override Size MeasureOverride(Size availableSize)
    {
        Build();
        double width = double.IsInfinity(availableSize.Width) ? 340 : availableSize.Width;
        return new Size(width, Pad * 2 + RowHeight * (_lines.Count + 1));
    }

    public override void Render(DrawingContext context)
    {
        context.DrawRectangle(Brushes.White, new Pen(Frame, 1), new Rect(Bounds.Size).Deflate(0.5), 6, 6);
        if (_lines.Count == 0) return;

        Text(context, $"Example · {_setCount} par2 set{(_setCount == 1 ? "" : "s")}", Pad, Pad, 11, Muted, Ui);
        for (int i = 0; i < _lines.Count; i++)
        {
            var line = _lines[i];
            double y = Pad + RowHeight * (i + 1);
            double x = Pad + line.Depth * Indent;

            // Tree guides: a vertical line for each open level, and a tick to this row.
            for (int d = 1; d <= line.Depth; d++)
            {
                double gx = Pad + (d - 1) * Indent + 4;
                context.DrawLine(Guide, new Point(gx, y), new Point(gx, y + RowHeight));
                if (d == line.Depth) context.DrawLine(Guide, new Point(gx, y + RowHeight / 2), new Point(x - 3, y + RowHeight / 2));
            }

            switch (line.Kind)
            {
                case Kind.Folder:
                    Text(context, line.Text, x, y, 12, Ink, Ui, FontWeight.SemiBold);
                    break;
                case Kind.File:
                    context.DrawEllipse(line.Brush, null, new Point(x + Dot / 2, y + RowHeight / 2), Dot / 2, Dot / 2);
                    var name = Text(context, line.Text, x + Dot + 5, y, 12, Ink, Mono);
                    if (line.Note is not null) Text(context, line.Note, x + Dot + 11 + name, y, 11, Muted, Ui);
                    break;
                case Kind.Par2:
                    // "+ name.par2" in the colour of what it covers, on a light band so it reads as an addition.
                    var band = new Rect(x - 2, y + 1, Bounds.Width - x - Pad + 2, RowHeight - 2);
                    context.DrawRectangle(new SolidColorBrush(((ISolidColorBrush)line.Brush!).Color, 0.08), null, band, 3, 3);
                    var w = Text(context, "+ " + line.Text, x, y, 12, line.Brush!, Mono, FontWeight.SemiBold);
                    if (line.Note is not null) Text(context, line.Note, x + w + 8, y, 11, line.Brush!, Ui);
                    break;
            }
        }
    }

    /// <summary>Plans the example and lays it out as tree lines with the par2 files in place.</summary>
    private void Build()
    {
        _lines = [];
        if (Options is not { } options || Config is not { } config) return;
        var example = Example(config);
        var index = new RootIndex
        {
            RootPath = "root",
            Files = example.ToDictionary(f => f.Path, f => new FsFile(f.Path, f.Size, DateTime.UnixEpoch)),
            Sets = [],
            Coverage = new Dictionary<string, IReadOnlyList<ParSet>>(),
            UnreadablePar2Files = [],
            Excluded = new HashSet<string>(),
        };
        // The real root's folder rules do not apply to the example.
        var plan = new CreatePlanner(config with { FolderRules = [] }) { MemoryBudgetMB = 1024 }
            .Plan(index, "", options with { FollowFolderRules = false });
        _setCount = plan.Sets.Count;

        var brushOf = new Dictionary<PlannedSet, IBrush>();
        for (int i = 0; i < plan.Sets.Count; i++) brushOf[plan.Sets[i]] = Palette[i % Palette.Length];
        var setOf = plan.Sets.SelectMany(s => s.Files.Select(f => (f.RelPath, Set: s))).ToDictionary(x => x.RelPath, x => x.Set);

        _lines.Add(new Line(0, Kind.Folder, "root", null, null));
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
                _lines.Add(new Line(depth, Kind.File, file, brushOf[set], Size(example.First(f => f.Path == rel).Size)));
                if (set.Strategy == PlannedStrategy.PerFile)
                    _lines.Add(new Line(depth, Kind.Par2, RootIndexer.FileName(set.Par2Path), brushOf[set], null));
            }
            foreach (var sub in entries.Where(e => e.Contains('/')).Select(e => e[..e.IndexOf('/')]).Distinct())
            {
                _lines.Add(new Line(depth, Kind.Folder, sub, null, null));
                Folder(Prefix(sub), depth + 1);
            }
            // Folder sets written here: at the end of the folder, with what they cover when that is not obvious.
            foreach (var set in plan.Sets.Where(s => s.Strategy == PlannedStrategy.PerFolder && s.BaseFolder == folder))
            {
                bool below = set.Files.Any(f => RootIndexer.DirName(f.RelPath) != folder);
                _lines.Add(new Line(depth, Kind.Par2, RootIndexer.FileName(set.Par2Path), brushOf[set],
                    $"{set.Files.Count} file{(set.Files.Count == 1 ? "" : "s")}{(below ? ", subfolders included" : "")}"));
            }
        }
    }

    private static string Size(long b) => b >= 1L << 30 ? $"{b / (double)(1L << 30):0.#} GB" : $"{b / (double)(1L << 20):0} MB";

    /// <returns>The drawn width.</returns>
    private static double Text(DrawingContext context, string text, double x, double y, double size, IBrush brush, Typeface face,
        FontWeight weight = FontWeight.Normal)
    {
        var ft = new FormattedText(text, CultureInfo.CurrentUICulture, FlowDirection.LeftToRight,
            new Typeface(face.FontFamily, FontStyle.Normal, weight), size, brush);
        context.DrawText(ft, new Point(x, y + (RowHeight - ft.Height) / 2));
        return ft.Width;
    }
}

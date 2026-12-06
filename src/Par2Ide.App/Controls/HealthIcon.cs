using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Par2Ide.Core.Indexing;

namespace Par2Ide.App.Controls;

/// <summary>
/// One icon per health state (doc/ui.md). Every state has its own shape and its own colour, so states can be told
/// apart by either alone:
/// intact = green disc with check, unverified = blue disc with question mark, overdue = amber disc with hourglass,
/// changed = magenta disc with delta, no parity = grey dashed ring, gone = slate ring with slash,
/// damaged = red disc with crack.
/// </summary>
public sealed class HealthIcon : Control
{
    public static readonly StyledProperty<Health?> HealthProperty =
        AvaloniaProperty.Register<HealthIcon, Health?>(nameof(Health));

    static HealthIcon() => AffectsRender<HealthIcon>(HealthProperty);

    public Health? Health
    {
        get => GetValue(HealthProperty);
        set => SetValue(HealthProperty, value);
    }

    public static readonly IReadOnlyDictionary<Health, Color> Colors = new Dictionary<Health, Color>
    {
        [Core.Indexing.Health.Intact] = Color.Parse("#2E7D32"),
        [Core.Indexing.Health.Unverified] = Color.Parse("#1565C0"),
        [Core.Indexing.Health.Overdue] = Color.Parse("#8A5300"),
        [Core.Indexing.Health.Changed] = Color.Parse("#AD1457"),
        [Core.Indexing.Health.NoParity] = Color.Parse("#7B838E"),
        [Core.Indexing.Health.Gone] = Color.Parse("#37474F"),
        [Core.Indexing.Health.Damaged] = Color.Parse("#C62828"),
    };


    private static readonly Geometry Check = Geometry.Parse("M5.2,9.3 L7.6,11.7 L12.6,6.7");
    private static readonly Geometry Crack = Geometry.Parse("M8,2.5 L10,6.5 L7,9 L10.2,11.5 L8.6,15.5");
    private static readonly Geometry Delta = Geometry.Parse("M9,4.6 L13.4,12.6 L4.6,12.6 Z");
    private static readonly Geometry Slash = Geometry.Parse("M4.2,13.8 L13.8,4.2");
    private static readonly Geometry Question = Geometry.Parse("M6.6,7 C6.6,5.4 7.7,4.5 9,4.5 C10.4,4.5 11.4,5.4 11.4,6.7 C11.4,8.5 9,8.6 9,10.6");
    private static readonly Geometry Hourglass = Geometry.Parse(
        "M5.9,4.2 L12.1,4.2 M5.9,13.8 L12.1,13.8 " +
        "M6.7,4.2 C6.7,7.2 9,7.8 9,9 C9,10.2 6.7,10.8 6.7,13.8 M11.3,4.2 C11.3,7.2 9,7.8 9,9 C9,10.2 11.3,10.8 11.3,13.8");
    private static readonly Geometry Sand = Geometry.Parse("M7.4,13.4 L10.6,13.4 L9,11.3 Z M7.9,6.2 L10.1,6.2 L9,7.6 Z");

    protected override Size MeasureOverride(Size availableSize) => new(18, 18);

    public override void Render(DrawingContext context)
    {
        if (Health is not { } h) return;
        var scale = Math.Min(Bounds.Width, Bounds.Height) / 18.0;
        using var _ = context.PushTransform(Matrix.CreateScale(scale, scale));
        var center = new Point(9, 9);
        var color = new SolidColorBrush(Colors[h]);
        var white = new Pen(Brushes.White, 1.8, lineCap: PenLineCap.Round, lineJoin: PenLineJoin.Round);
        switch (h)
        {
            case Core.Indexing.Health.Intact:
                context.DrawEllipse(color, null, center, 8, 8);
                context.DrawGeometry(null, white, Check);
                break;
            case Core.Indexing.Health.Unverified:
                context.DrawEllipse(color, null, center, 8, 8);
                context.DrawGeometry(null, white, Question);
                context.DrawEllipse(Brushes.White, null, new Point(9, 13.3), 1.1, 1.1);
                break;
            case Core.Indexing.Health.Overdue:
                context.DrawEllipse(color, null, center, 8, 8);
                context.DrawGeometry(null, new Pen(Brushes.White, 1.3, lineCap: PenLineCap.Round, lineJoin: PenLineJoin.Round), Hourglass);
                context.DrawGeometry(Brushes.White, null, Sand);
                break;
            case Core.Indexing.Health.Changed:
                context.DrawEllipse(color, null, center, 8, 8);
                context.DrawGeometry(null, new Pen(Brushes.White, 1.6, lineJoin: PenLineJoin.Round), Delta);
                break;
            case Core.Indexing.Health.NoParity:
                context.DrawEllipse(null, new Pen(color, 1.4, new DashStyle([1.9, 1.6], 0)), center, 7.5, 7.5);
                break;
            case Core.Indexing.Health.Gone:
                context.DrawEllipse(null, new Pen(color, 1.8), center, 7.1, 7.1);
                context.DrawGeometry(null, new Pen(color, 1.8, lineCap: PenLineCap.Round), Slash);
                break;
            case Core.Indexing.Health.Damaged:
                context.DrawEllipse(color, null, center, 8, 8);
                context.DrawGeometry(null, new Pen(Brushes.White, 1.6, lineCap: PenLineCap.Round, lineJoin: PenLineJoin.Round), Crack);
                break;
        }
    }
}

using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Par2Manager.App.ViewModels;

namespace Par2Manager.App.Controls;

/// <summary>
/// One row's piece of a set's } bracket in the plan tree: the rows of a set together draw one brace, with a stroke
/// to the par2 file on the label row. A per-file set is a straight stroke.
/// </summary>
public sealed class BracketCell : Control
{
    public static readonly StyledProperty<BracketPart> PartProperty =
        AvaloniaProperty.Register<BracketCell, BracketPart>(nameof(Part));

    public static readonly StyledProperty<IBrush?> BrushProperty =
        AvaloniaProperty.Register<BracketCell, IBrush?>(nameof(Brush));

    public static readonly StyledProperty<bool> IsLabelProperty =
        AvaloniaProperty.Register<BracketCell, bool>(nameof(IsLabel));

    static BracketCell() => AffectsRender<BracketCell>(PartProperty, BrushProperty, IsLabelProperty);

    public BracketPart Part { get => GetValue(PartProperty); set => SetValue(PartProperty, value); }
    public IBrush? Brush { get => GetValue(BrushProperty); set => SetValue(BrushProperty, value); }
    public bool IsLabel { get => GetValue(IsLabelProperty); set => SetValue(IsLabelProperty, value); }

    public override void Render(DrawingContext context)
    {
        if (Part == BracketPart.None || Brush is null) return;
        var pen = new Pen(Brush, 2, lineCap: PenLineCap.Round, lineJoin: PenLineJoin.Round);
        double h = Bounds.Height, w = Bounds.Width, mid = h / 2;
        const double x0 = 4, x1 = 10, r = 5; // brace: from x0 curving to the spine at x1
        // Invariant: with a Dutch culture, 12.5 would become "12,5" and break the path syntax.
        static string F(FormattableString f) => f.ToString(System.Globalization.CultureInfo.InvariantCulture);
        string d = Part switch
        {
            BracketPart.Line => F($"M{x0},{mid} H{w}"),
            BracketPart.Single => F($"M{x0},3 Q{x1},3 {x1},8 V{mid - 3} Q{x1},{mid} {x1 + r},{mid} Q{x1},{mid} {x1},{mid + 3} V{h - 8} Q{x1},{h - 3} {x0},{h - 3}"),
            BracketPart.Top => F($"M{x0},{mid} Q{x1},{mid} {x1},{mid + r} V{h}"),
            BracketPart.Middle => F($"M{x1},0 V{h}"),
            BracketPart.Bottom => F($"M{x1},0 V{mid - r} Q{x1},{mid} {x0},{mid}"),
            _ => "",
        };
        if (Part != BracketPart.Line && IsLabel) d += F($" M{x1},{mid} H{w}"); // stroke to the par2 file
        context.DrawGeometry(null, pen, Geometry.Parse(d));
    }
}

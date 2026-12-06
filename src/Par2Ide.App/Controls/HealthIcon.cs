using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Par2Ide.Core.Indexing;

namespace Par2Ide.App.Controls;

/// <summary>
/// The four health icons of doc/ui.md: intact (green check), dirty (amber spiderweb), damaged (red crack),
/// missing parity (grey dashed circle). Each state differs in shape, not only in colour.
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

    private static readonly IBrush Green = new SolidColorBrush(Color.Parse("#2E7D32"));
    private static readonly IBrush Red = new SolidColorBrush(Color.Parse("#C62828"));
    private static readonly IBrush AmberFill = new SolidColorBrush(Color.Parse("#FDF0D9"));
    private static readonly IBrush AmberLine = new SolidColorBrush(Color.Parse("#8A5300"));
    private static readonly IBrush AmberRing = new SolidColorBrush(Color.Parse("#B26A00"));
    private static readonly IBrush Grey = new SolidColorBrush(Color.Parse("#7B838E"));

    private static readonly Geometry Check = Geometry.Parse("M5.2,9.3 L7.6,11.7 L12.6,6.7");
    private static readonly Geometry Crack = Geometry.Parse("M8,2.5 L10,6.5 L7,9 L10.2,11.5 L8.6,15.5");
    private static readonly Geometry Web = Geometry.Parse(
        "M9,1.5 L9,16.5 M1.5,9 L16.5,9 M3.7,3.7 L14.3,14.3 M14.3,3.7 L3.7,14.3 " +
        "M9,5.5 L11.5,6.5 L12.5,9 L11.5,11.5 L9,12.5 L6.5,11.5 L5.5,9 L6.5,6.5 Z " +
        "M9,3 L13.2,4.8 L15,9 L13.2,13.2 L9,15 L4.8,13.2 L3,9 L4.8,4.8 Z");

    protected override Size MeasureOverride(Size availableSize) => new(18, 18);

    public override void Render(DrawingContext context)
    {
        if (Health is not { } h) return;
        var scale = Math.Min(Bounds.Width, Bounds.Height) / 18.0;
        using var _ = context.PushTransform(Matrix.CreateScale(scale, scale));
        var center = new Point(9, 9);
        switch (h)
        {
            case Core.Indexing.Health.Intact:
                context.DrawEllipse(Green, null, center, 8, 8);
                context.DrawGeometry(null, new Pen(Brushes.White, 1.8, lineCap: PenLineCap.Round, lineJoin: PenLineJoin.Round), Check);
                break;
            case Core.Indexing.Health.Dirty:
                context.DrawEllipse(AmberFill, new Pen(AmberRing, 1.2), center, 8, 8);
                using (context.PushGeometryClip(new EllipseGeometry(new Rect(1, 1, 16, 16))))
                    context.DrawGeometry(null, new Pen(AmberLine, 0.9), Web);
                break;
            case Core.Indexing.Health.Damaged:
                context.DrawEllipse(Red, null, center, 8, 8);
                context.DrawGeometry(null, new Pen(Brushes.White, 1.6, lineCap: PenLineCap.Round, lineJoin: PenLineJoin.Round), Crack);
                break;
            case Core.Indexing.Health.MissingParity:
                context.DrawEllipse(null, new Pen(Grey, 1.4, new DashStyle([1.9, 1.6], 0)), center, 7.5, 7.5);
                break;
        }
    }
}

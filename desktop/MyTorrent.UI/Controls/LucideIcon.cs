using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;

namespace MyTorrent.UI.Controls;

/// <summary>
/// Renders official 24x24 Lucide stroke SVG paths cleanly at any DPI with crisp rounded caps/joins.
/// </summary>
public sealed class LucideIcon : Control
{
    public static readonly StyledProperty<string> KindProperty =
        AvaloniaProperty.Register<LucideIcon, string>(nameof(Kind), "search");

    public static readonly StyledProperty<double> SizeProperty =
        AvaloniaProperty.Register<LucideIcon, double>(nameof(Size), 16.0);

    public static readonly StyledProperty<double> StrokeThicknessProperty =
        AvaloniaProperty.Register<LucideIcon, double>(nameof(StrokeThickness), 1.75);

    public static readonly StyledProperty<IBrush?> ForegroundProperty =
        AvaloniaProperty.Register<LucideIcon, IBrush?>(nameof(Foreground));

    static LucideIcon()
    {
        AffectsRender<LucideIcon>(KindProperty, SizeProperty, StrokeThicknessProperty, ForegroundProperty);
        AffectsMeasure<LucideIcon>(SizeProperty);
    }

    public string Kind
    {
        get => GetValue(KindProperty);
        set => SetValue(KindProperty, value);
    }

    public double Size
    {
        get => GetValue(SizeProperty);
        set => SetValue(SizeProperty, value);
    }

    public double StrokeThickness
    {
        get => GetValue(StrokeThicknessProperty);
        set => SetValue(StrokeThicknessProperty, value);
    }

    public IBrush? Foreground
    {
        get => GetValue(ForegroundProperty);
        set => SetValue(ForegroundProperty, value);
    }

    protected override Size MeasureOverride(Size availableSize)
    {
        var s = double.IsNaN(Size) || Size <= 0 ? 16.0 : Size;
        return new Size(s, s);
    }

    public override void Render(DrawingContext context)
    {
        base.Render(context);
        var key = $"Lucide.{Kind}";
        if (!this.TryFindResource(key, ActualThemeVariant, out var res) &&
            !(Application.Current?.TryFindResource(key, ActualThemeVariant, out res) ?? false))
        {
            return;
        }

        if (res is not Geometry geom)
            return;

        var brush = Foreground ?? (this.GetValue(Avalonia.Controls.Documents.TextElement.ForegroundProperty) as IBrush) ?? Brushes.White;
        var s = Math.Min(Bounds.Width, Bounds.Height);
        if (s <= 0) s = Size;

        var scale = s / 24.0;
        var dx = (Bounds.Width - s) / 2.0;
        var dy = (Bounds.Height - s) / 2.0;

        var pen = new Pen(brush, StrokeThickness, lineCap: PenLineCap.Round, lineJoin: PenLineJoin.Round);
        using (context.PushTransform(Matrix.CreateScale(scale, scale) * Matrix.CreateTranslation(dx, dy)))
        {
            context.DrawGeometry(null, pen, geom);
        }
    }
}

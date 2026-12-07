using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;

namespace AgenStart.Desktop.Views;

/// <summary>
/// A small speed graph: the recent speeds as a line over a fading area, the latest one marked by
/// a dot. Scaled to the highest speed shown, so the shape reads at a glance whatever the line speed.
/// </summary>
public sealed class SpeedSparkline : Control
{
    public static readonly StyledProperty<IReadOnlyList<double>?> ValuesProperty =
        AvaloniaProperty.Register<SpeedSparkline, IReadOnlyList<double>?>(nameof(Values));

    public static readonly StyledProperty<IBrush?> StrokeProperty =
        AvaloniaProperty.Register<SpeedSparkline, IBrush?>(nameof(Stroke));

    public static readonly StyledProperty<double> StrokeThicknessProperty =
        AvaloniaProperty.Register<SpeedSparkline, double>(nameof(StrokeThickness), 1.5);

    static SpeedSparkline()
    {
        AffectsRender<SpeedSparkline>(ValuesProperty, StrokeProperty, StrokeThicknessProperty);
    }

    public IReadOnlyList<double>? Values
    {
        get => GetValue(ValuesProperty);
        set => SetValue(ValuesProperty, value);
    }

    public IBrush? Stroke
    {
        get => GetValue(StrokeProperty);
        set => SetValue(StrokeProperty, value);
    }

    public double StrokeThickness
    {
        get => GetValue(StrokeThicknessProperty);
        set => SetValue(StrokeThicknessProperty, value);
    }

    /// <summary>
    /// Where each value sits in a <paramref name="width"/> by <paramref name="height"/> box, oldest
    /// on the left, the highest value at the top; all on the baseline when nothing moved.
    /// </summary>
    public static Point[] Layout(IReadOnlyList<double> values, double width, double height, double inset)
    {
        ArgumentNullException.ThrowIfNull(values);
        if (values.Count < 2 || width <= 0 || height <= 2 * inset)
        {
            return [];
        }

        var max = values.Max();
        var usable = height - (2 * inset);
        var step = (width - (2 * inset)) / (values.Count - 1);
        var points = new Point[values.Count];
        for (var index = 0; index < values.Count; index++)
        {
            var ratio = max > 0 ? Math.Clamp(values[index] / max, 0, 1) : 0;
            points[index] = new Point(inset + (index * step), inset + (usable * (1 - ratio)));
        }

        return points;
    }

    public override void Render(DrawingContext context)
    {
        if (Values is not { } values || Stroke is not { } stroke)
        {
            return;
        }

        var thickness = StrokeThickness;
        var dotRadius = thickness + 1;
        var points = Layout(values, Bounds.Width, Bounds.Height, dotRadius);
        if (points.Length < 2)
        {
            return;
        }

        var color = stroke is ISolidColorBrush solid ? solid.Color : Colors.Gray;
        var area = new StreamGeometry();
        using (var geometry = area.Open())
        {
            geometry.BeginFigure(new Point(points[0].X, Bounds.Height), true);
            foreach (var point in points)
            {
                geometry.LineTo(point);
            }

            geometry.LineTo(new Point(points[^1].X, Bounds.Height));
            geometry.EndFigure(true);
        }

        var fill = new LinearGradientBrush
        {
            StartPoint = new RelativePoint(0, 0, RelativeUnit.Relative),
            EndPoint = new RelativePoint(0, 1, RelativeUnit.Relative),
            GradientStops =
            {
                new GradientStop(Color.FromArgb(90, color.R, color.G, color.B), 0),
                new GradientStop(Color.FromArgb(0, color.R, color.G, color.B), 1)
            }
        };
        context.DrawGeometry(fill, null, area);

        var line = new StreamGeometry();
        using (var geometry = line.Open())
        {
            geometry.BeginFigure(points[0], false);
            for (var index = 1; index < points.Length; index++)
            {
                geometry.LineTo(points[index]);
            }

            geometry.EndFigure(false);
        }

        var pen = new Pen(stroke, thickness, lineCap: PenLineCap.Round, lineJoin: PenLineJoin.Round);
        context.DrawGeometry(null, pen, line);
        context.DrawEllipse(stroke, null, points[^1], dotRadius, dotRadius);
    }
}

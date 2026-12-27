using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;

namespace LiberaEspaco.Views.Controls;

/// <summary>Uma leitura do gráfico ao vivo. Value de 0 a 100; Label é o que o mouse mostra.</summary>
public readonly record struct LivePoint(DateTime Time, double Value, string Label);

/// <summary>Linha do último minuto, com o agora na direita. O mouse mostra o valor de cada instante.</summary>
public sealed class LiveChart : FrameworkElement
{
    public const double Seconds = 60;

    public static readonly DependencyProperty PointsProperty = DependencyProperty.Register(nameof(Points), typeof(IReadOnlyList<LivePoint>), typeof(LiveChart),
        new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.AffectsRender));
    /// <summary>Valor do topo. Zero ajusta ao maior valor à vista (a rede quase nunca passa de poucos por cento do cabo).</summary>
    public static readonly DependencyProperty MaximumProperty = DependencyProperty.Register(nameof(Maximum), typeof(double), typeof(LiveChart),
        new FrameworkPropertyMetadata(100d, FrameworkPropertyMetadataOptions.AffectsRender));

    public IReadOnlyList<LivePoint>? Points { get => (IReadOnlyList<LivePoint>?)GetValue(PointsProperty); set => SetValue(PointsProperty, value); }
    public double Maximum { get => (double)GetValue(MaximumProperty); set => SetValue(MaximumProperty, value); }

    private readonly ToolTip _tip = new() { Placement = System.Windows.Controls.Primitives.PlacementMode.Mouse };
    private double? _mouse;

    public LiveChart()
    {
        ToolTip = _tip;
        ToolTipService.SetInitialShowDelay(this, 100);
    }

    private Brush Paint(string key) => TryFindResource(key) as Brush ?? Brushes.Gray;

    /// <summary>Posições (0..1) dos pontos ainda dentro do minuto; y cresce para cima.</summary>
    internal static List<Point> Layout(IReadOnlyList<LivePoint> points, double maximum)
    {
        if (points.Count == 0) return [];
        var end = points[^1].Time;
        var top = maximum > 0 ? maximum : Math.Max(1e-6, points.Max(p => p.Value) * 1.15);
        return points.Select(p => new Point(1 - (end - p.Time).TotalSeconds / Seconds, Math.Clamp(p.Value / top, 0, 1))).ToList();
    }

    private List<Point> Pixels() => Points is { Count: > 0 } p && ActualWidth > 20 && ActualHeight > 10
        ? Layout(p, Maximum).Select(q => new Point(q.X * (ActualWidth - 4), 2 + (1 - q.Y) * (ActualHeight - 4))).ToList() : [];

    protected override void OnRender(DrawingContext dc)
    {
        dc.DrawRectangle(Brushes.Transparent, null, new Rect(0, 0, ActualWidth, ActualHeight));
        var y = Math.Floor(ActualHeight) - 0.5;
        dc.DrawLine(new Pen(Paint("BorderBrush"), 1), new Point(0, y), new Point(ActualWidth, y));
        var points = Pixels();
        if (points.Count < 2) return;

        dc.PushClip(new RectangleGeometry(new Rect(0, 0, ActualWidth, ActualHeight)));
        var area = new StreamGeometry();
        using (var g = area.Open())
        {
            g.BeginFigure(new Point(points[0].X, ActualHeight), true, true);
            g.PolyLineTo(points, false, false);
            g.LineTo(new Point(points[^1].X, ActualHeight), false, false);
        }
        area.Freeze();
        var line = new StreamGeometry();
        using (var g = line.Open())
        {
            g.BeginFigure(points[0], false, false);
            g.PolyLineTo(points.Skip(1).ToList(), true, true);
        }
        line.Freeze();
        dc.PushOpacity(0.12);
        dc.DrawGeometry(Paint("AccentBrush"), null, area);
        dc.Pop();
        dc.DrawGeometry(null, new Pen(Paint("AccentBrush"), 1.75) { LineJoin = PenLineJoin.Round, StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round }, line);
        if (Hover(points) is { } i) dc.DrawEllipse(Paint("AccentBrush"), new Pen(Paint("SurfaceBrush"), 1.5), points[i], 4, 4);
        dc.Pop();
    }

    private int? Hover(List<Point> points) => _mouse is { } x && points.Count > 0 ? Enumerable.Range(0, points.Count).MinBy(i => Math.Abs(points[i].X - x)) : null;

    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);
        _mouse = e.GetPosition(this).X;
        if (Hover(Pixels()) is { } i && Points is { } p)
        {
            var ago = (int)Math.Round((p[^1].Time - p[i].Time).TotalSeconds);
            _tip.Content = (ago == 0 ? L.T("agora") : L.F("há {0} s", ago)) + ": " + p[i].Label;
        }
        else _tip.Content = L.T("último minuto");
        InvalidateVisual();
    }

    protected override void OnMouseLeave(MouseEventArgs e)
    {
        base.OnMouseLeave(e);
        _mouse = null;
        InvalidateVisual();
    }
}

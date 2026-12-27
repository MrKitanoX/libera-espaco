using System.Globalization;
using System.Windows;
using System.Windows.Automation.Peers;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using LiberaEspaco.Models;
using LiberaEspaco.Services;

namespace LiberaEspaco.Views.Controls;

/// <summary>
/// Linha discreta do espaço livre ao longo dos dias. Embaixo, data e valor da primeira e da última amostra;
/// o mouse (ou as setas do teclado) mostra cada dia. Com menos de duas amostras não desenha nada.
/// </summary>
public sealed class SparklineControl : FrameworkElement
{
    private static DependencyProperty Reg(string name, Type type) => DependencyProperty.Register(name, type, typeof(SparklineControl),
        new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.AffectsRender, (d, _) => ((SparklineControl)d).SetHover(-1)));

    public static readonly DependencyProperty SamplesProperty = Reg(nameof(Samples), typeof(IReadOnlyList<SpaceSample>));
    public static readonly DependencyProperty StrokeProperty = Reg(nameof(Stroke), typeof(Brush));
    public static readonly DependencyProperty SurfaceProperty = Reg(nameof(Surface), typeof(Brush));
    public static readonly DependencyProperty AxisProperty = Reg(nameof(Axis), typeof(Brush));
    public static readonly DependencyProperty TextProperty = Reg(nameof(Text), typeof(Brush));

    public IReadOnlyList<SpaceSample>? Samples { get => (IReadOnlyList<SpaceSample>?)GetValue(SamplesProperty); set => SetValue(SamplesProperty, value); }
    public Brush? Stroke { get => (Brush?)GetValue(StrokeProperty); set => SetValue(StrokeProperty, value); }
    /// <summary>Fundo por trás do gráfico, usado no anel dos marcadores.</summary>
    public Brush? Surface { get => (Brush?)GetValue(SurfaceProperty); set => SetValue(SurfaceProperty, value); }
    public Brush? Axis { get => (Brush?)GetValue(AxisProperty); set => SetValue(AxisProperty, value); }
    public Brush? Text { get => (Brush?)GetValue(TextProperty); set => SetValue(TextProperty, value); }

    private const double Side = 6, Top = 7, LabelHeight = 20, FontSize = 11;
    private static readonly Typeface Face = new("Segoe UI Variable Text, Segoe UI");
    private readonly ToolTip _tip = new() { Placement = System.Windows.Controls.Primitives.PlacementMode.Relative };
    private int _hover = -1;

    public SparklineControl()
    {
        Focusable = true;
        FocusVisualStyle = null; // o marcador do dia selecionado mostra o foco
        _tip.PlacementTarget = this;
    }

    /// <summary>Posição (0..1) de cada amostra: x pela data, y pelo espaço livre (1 = mais livre).
    /// A escala cobre ao menos 2% da unidade, para uma oscilação mínima não parecer uma queda.</summary>
    internal static List<Point> Normalize(IReadOnlyList<SpaceSample> s)
    {
        double min = s.Min(x => x.Free), max = s.Max(x => x.Free);
        var pad = Math.Max(0, s.Max(x => x.Total) * 0.02 - (max - min)) / 2;
        min -= pad; max += pad;
        double x0 = s[0].Date.DayNumber, w = Math.Max(1, s[^1].Date.DayNumber - x0), h = Math.Max(1, max - min);
        return s.Select(x => new Point((x.Date.DayNumber - x0) / w, (x.Free - min) / h)).ToList();
    }

    private List<Point> Layout()
    {
        if (Samples is not { Count: >= 2 } s || ActualWidth < 40 || ActualHeight < 40) return [];
        double w = ActualWidth - 2 * Side, h = ActualHeight - Top - LabelHeight - 5;
        return Normalize(s).Select(p => new Point(Side + p.X * w, Top + (1 - p.Y) * h)).ToList();
    }

    protected override void OnRender(DrawingContext dc)
    {
        dc.DrawRectangle(Brushes.Transparent, null, new Rect(0, 0, ActualWidth, ActualHeight));
        var points = Layout();
        if (points.Count == 0) return;
        var s = Samples!;

        var line = new StreamGeometry();
        using (var g = line.Open())
        {
            g.BeginFigure(points[0], false, false);
            g.PolyLineTo(points.Skip(1).ToList(), true, true);
        }
        line.Freeze();
        dc.DrawGeometry(null, new Pen(Stroke, 2) { LineJoin = PenLineJoin.Round, StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round }, line);

        var bottom = ActualHeight - LabelHeight;
        if (_hover >= 0 && _hover < points.Count)
        {
            var x = Math.Round(points[_hover].X) + 0.5;
            dc.DrawLine(new Pen(Axis, 1), new Point(x, 0), new Point(x, bottom));
            Dot(dc, points[_hover]);
        }
        else Dot(dc, points[^1]);

        var end = Label(Caption(s[^1]));
        dc.DrawText(end, new Point(ActualWidth - end.Width, bottom + 3));
        var start = Label(Caption(s[0]));
        if (start.Width + end.Width + 12 < ActualWidth) dc.DrawText(start, new Point(0, bottom + 3));
    }

    private void Dot(DrawingContext dc, Point p)
    {
        dc.DrawEllipse(Surface, null, p, 6, 6);
        dc.DrawEllipse(Stroke, null, p, 4, 4);
    }

    private static string Caption(SpaceSample s) =>
        (s.Date == DateOnly.FromDateTime(DateTime.Now) ? L.T("Hoje") : SpaceTrend.DayText(s.Date)) + " · " + Format.Bytes(s.Free);

    private FormattedText Label(string text) =>
        new(text, CultureInfo.CurrentUICulture, FlowDirection.LeftToRight, Face, FontSize, Text, VisualTreeHelper.GetDpi(this).PixelsPerDip);

    internal void SetHover(int index)
    {
        if (index == _hover) return;
        _hover = index;
        var points = index < 0 ? [] : Layout();
        if (index >= 0 && index < points.Count)
        {
            _tip.Content = L.F("{0} livres", Format.Bytes(Samples![index].Free)) + "\n" + SpaceTrend.DayText(Samples[index].Date);
            _tip.HorizontalOffset = points[index].X + 10;
            _tip.VerticalOffset = -34;
            _tip.IsOpen = IsVisible;
        }
        else _tip.IsOpen = false;
        InvalidateVisual();
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);
        var x = e.GetPosition(this).X;
        var points = Layout();
        if (points.Count > 0) SetHover(Enumerable.Range(0, points.Count).MinBy(i => Math.Abs(points[i].X - x)));
    }

    protected override void OnMouseLeave(MouseEventArgs e) { base.OnMouseLeave(e); SetHover(-1); }
    protected override void OnGotKeyboardFocus(KeyboardFocusChangedEventArgs e) { base.OnGotKeyboardFocus(e); SetHover((Samples?.Count ?? 0) - 1); }
    protected override void OnLostKeyboardFocus(KeyboardFocusChangedEventArgs e) { base.OnLostKeyboardFocus(e); SetHover(-1); }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        base.OnKeyDown(e);
        var count = Samples?.Count ?? 0;
        if (count < 2 || e.Key is not (Key.Left or Key.Right)) return;
        SetHover(Math.Clamp((_hover < 0 ? count - 1 : _hover) + (e.Key == Key.Left ? -1 : 1), 0, count - 1));
        e.Handled = true;
    }

    protected override AutomationPeer OnCreateAutomationPeer() => new FrameworkElementAutomationPeer(this);
}

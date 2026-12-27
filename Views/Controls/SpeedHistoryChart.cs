using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using LiberaEspaco.Models;
using LiberaEspaco.Services;
using LiberaEspaco.ViewModels;

namespace LiberaEspaco.Views.Controls;

/// <summary>Linhas de download e upload dos últimos testes, do mais antigo ao mais novo, com escala desde zero.</summary>
public sealed class SpeedHistoryChart : FrameworkElement
{
    public static readonly DependencyProperty ItemsProperty = DependencyProperty.Register(nameof(Items), typeof(IReadOnlyList<SpeedTestResult>), typeof(SpeedHistoryChart),
        new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.AffectsRender));

    public IReadOnlyList<SpeedTestResult>? Items { get => (IReadOnlyList<SpeedTestResult>?)GetValue(ItemsProperty); set => SetValue(ItemsProperty, value); }

    private const double LabelWidth = 44, Pad = 7;
    private readonly ToolTip _tip = new() { Placement = System.Windows.Controls.Primitives.PlacementMode.Mouse };
    private int _hover = -1;

    public SpeedHistoryChart()
    {
        ToolTip = _tip;
        ToolTipService.SetInitialShowDelay(this, 100);
    }

    private Brush Paint(string key) => TryFindResource(key) as Brush ?? Brushes.Gray;

    /// <summary>Menor topo "redondo" (1, 2, 2,5 ou 5 × potência de 10) que cobre o valor.</summary>
    public static double NiceMax(double value)
    {
        if (value <= 0) return 1;
        var power = Math.Pow(10, Math.Floor(Math.Log10(value)));
        foreach (var step in new[] { 1, 2, 2.5, 5, 10 })
            if (value <= step * power * 1.0001) return step * power;
        return 10 * power;
    }

    private double X(int i, int count) => LabelWidth + Pad + (ActualWidth - LabelWidth - 2 * Pad) * (count < 2 ? 0.5 : i / (double)(count - 1));

    protected override void OnRender(DrawingContext dc)
    {
        dc.DrawRectangle(Brushes.Transparent, null, new Rect(0, 0, ActualWidth, ActualHeight));
        if (Items is not { Count: > 0 } items || ActualWidth < 100 || ActualHeight < 40) return;
        var max = NiceMax(items.Max(r => Math.Max(r.DownloadMbps, r.UploadMbps ?? 0)));
        double Y(double v) => ActualHeight - Pad - v / max * (ActualHeight - 2 * Pad);

        var grid = new Pen(Paint("BorderBrush"), 1);
        foreach (var v in new[] { 0, max / 2, max })
        {
            var y = Math.Round(Y(v)) + 0.5;
            dc.DrawLine(grid, new Point(LabelWidth, y), new Point(ActualWidth, y));
            var text = new FormattedText(v.ToString("#,0.##"), CultureInfo.CurrentCulture, FlowDirection.LeftToRight, new Typeface("Segoe UI"), 11, Paint("TextDimBrush"),
                VisualTreeHelper.GetDpi(this).PixelsPerDip);
            dc.DrawText(text, new Point(LabelWidth - 8 - text.Width, y - text.Height / 2));
        }
        if (_hover >= 0 && _hover < items.Count) dc.DrawLine(new Pen(Paint("HoverBorderBrush"), 1), new Point(X(_hover, items.Count), 0), new Point(X(_hover, items.Count), ActualHeight));

        Series(dc, items, r => r.UploadMbps, Y, Paint("OkBrush"));
        Series(dc, items, r => r.DownloadMbps, Y, Paint("AccentBrush"));
    }

    private void Series(DrawingContext dc, IReadOnlyList<SpeedTestResult> items, Func<SpeedTestResult, double?> value, Func<double, double> y, Brush brush)
    {
        var pen = new Pen(brush, 2) { LineJoin = PenLineJoin.Round, StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round };
        Point? previous = null;
        for (var i = 0; i < items.Count; i++)
        {
            // upload não medido abre um vazio na linha, não um zero
            if (value(items[i]) is not { } v) { previous = null; continue; }
            var p = new Point(X(i, items.Count), y(v));
            if (previous is { } from) dc.DrawLine(pen, from, p);
            if (items.Count <= 15 || i == _hover) dc.DrawEllipse(brush, new Pen(Paint("SurfaceBrush"), 1.5), p, 4, 4);
            previous = p;
        }
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);
        if (Items is not { Count: > 0 } items) return;
        var x = e.GetPosition(this).X;
        var index = Enumerable.Range(0, items.Count).MinBy(i => Math.Abs(X(i, items.Count) - x));
        if (index == _hover) return;
        _hover = index;
        var row = new SpeedHistoryRow(items[index]);
        _tip.Content = row.WhenText + "\n" + L.T("Download") + ": " + row.DownloadText + "\n" + L.T("Upload") + ": " + row.UploadText;
        InvalidateVisual();
    }

    protected override void OnMouseLeave(MouseEventArgs e)
    {
        base.OnMouseLeave(e);
        _hover = -1;
        InvalidateVisual();
    }
}

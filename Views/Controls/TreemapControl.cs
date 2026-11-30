using System.Collections;
using System.Collections.Specialized;
using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using LiberaEspaco.Services;

namespace LiberaEspaco.Views.Controls;

/// <summary>Mapa de blocos (treemap "squarified") dos filhos da pasta atual. Clique seleciona; duplo clique abre a pasta.</summary>
public sealed class TreemapControl : FrameworkElement
{
    public static readonly DependencyProperty ItemsSourceProperty = DependencyProperty.Register(
        nameof(ItemsSource), typeof(IEnumerable), typeof(TreemapControl),
        new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.AffectsRender, OnItemsSourceChanged));

    public static readonly DependencyProperty SelectedNodeProperty = DependencyProperty.Register(
        nameof(SelectedNode), typeof(DiskNode), typeof(TreemapControl),
        new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.AffectsRender | FrameworkPropertyMetadataOptions.BindsTwoWayByDefault));

    public static readonly DependencyProperty OpenCommandProperty = DependencyProperty.Register(
        nameof(OpenCommand), typeof(ICommand), typeof(TreemapControl));

    public IEnumerable? ItemsSource { get => (IEnumerable?)GetValue(ItemsSourceProperty); set => SetValue(ItemsSourceProperty, value); }
    public DiskNode? SelectedNode { get => (DiskNode?)GetValue(SelectedNodeProperty); set => SetValue(SelectedNodeProperty, value); }
    public ICommand? OpenCommand { get => (ICommand?)GetValue(OpenCommandProperty); set => SetValue(OpenCommandProperty, value); }

    private readonly List<(Rect Rect, DiskNode Node)> _layout = [];
    private DiskNode? _hover;
    private readonly ToolTip _tip = new() { Placement = System.Windows.Controls.Primitives.PlacementMode.Mouse };

    private static readonly Color[] FolderColors =
    [
        Color.FromRgb(0x5B, 0x4F, 0xCF), Color.FromRgb(0x3F, 0x6F, 0xD8), Color.FromRgb(0x2E, 0x8C, 0x9E), Color.FromRgb(0x3E, 0x9B, 0x6A),
        Color.FromRgb(0x8A, 0x6B, 0xD1), Color.FromRgb(0xB0, 0x5C, 0x8E), Color.FromRgb(0xC2, 0x7A, 0x3A), Color.FromRgb(0x4C, 0x7F, 0xA8),
    ];

    private static Color FileColor(string name) => FileKinds.Kind(name) switch
    {
        "video" => Color.FromRgb(0xC0, 0x50, 0x4D),
        "audio" => Color.FromRgb(0xB9, 0x8B, 0x2E),
        "image" => Color.FromRgb(0x3E, 0x9B, 0x6A),
        "archive" => Color.FromRgb(0x80, 0x64, 0xA2),
        "diskimage" => Color.FromRgb(0x4F, 0x81, 0xBD),
        "installer" => Color.FromRgb(0xD0, 0x7A, 0x3A),
        "document" => Color.FromRgb(0x2E, 0x8C, 0x9E),
        _ => Color.FromRgb(0x5A, 0x65, 0x78)
    };

    public TreemapControl()
    {
        ToolTip = _tip;
        ToolTipService.SetInitialShowDelay(this, 250);
        ClipToBounds = true;
        Cursor = Cursors.Hand;
    }

    private static void OnItemsSourceChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        var c = (TreemapControl)d;
        if (e.OldValue is INotifyCollectionChanged o) o.CollectionChanged -= c.OnCollectionChanged;
        if (e.NewValue is INotifyCollectionChanged n) n.CollectionChanged += c.OnCollectionChanged;
        c.InvalidateVisual();
    }

    private void OnCollectionChanged(object? sender, NotifyCollectionChangedEventArgs e) => InvalidateVisual();

    protected override void OnRender(DrawingContext dc)
    {
        _layout.Clear();
        var bounds = new Rect(0, 0, ActualWidth, ActualHeight);
        dc.DrawRectangle(Brushes.Transparent, null, bounds);
        if (ItemsSource is null || bounds.Width < 10 || bounds.Height < 10) return;

        var nodes = ItemsSource.OfType<DiskNode>().Where(n => n.Size > 0).OrderByDescending(n => n.Size).Take(120).ToList();
        var total = nodes.Sum(n => (double)n.Size);
        if (total <= 0) return;
        var area = bounds.Width * bounds.Height;
        var areas = nodes.Select(n => n.Size / total * area).ToList();
        var rects = Squarify(areas, bounds);

        var dpi = VisualTreeHelper.GetDpi(this).PixelsPerDip;
        var typeface = new Typeface(new FontFamily("Segoe UI Variable Text, Segoe UI"), FontStyles.Normal, FontWeights.SemiBold, FontStretches.Normal);
        var folderIndex = 0;
        for (var i = 0; i < nodes.Count; i++)
        {
            var n = nodes[i];
            var r = rects[i];
            var inner = new Rect(r.X + 1, r.Y + 1, Math.Max(0, r.Width - 2), Math.Max(0, r.Height - 2));
            if (inner.Width < 1 || inner.Height < 1) continue;
            var color = n.IsAggregate ? Color.FromRgb(0x3A, 0x42, 0x52) : n.IsDirectory ? FolderColors[folderIndex++ % FolderColors.Length] : FileColor(n.Name);
            var selected = ReferenceEquals(n, SelectedNode);
            var hover = ReferenceEquals(n, _hover);
            var fill = new LinearGradientBrush(Lighten(color, hover ? 0.22 : 0.08), Darken(color, 0.18), 90);
            fill.Freeze();
            var pen = selected ? new Pen(Brushes.White, 2) : hover ? new Pen(new SolidColorBrush(Color.FromArgb(0xCC, 0xFF, 0xFF, 0xFF)), 1) : null;
            dc.DrawRoundedRectangle(fill, pen, inner, 4, 4);
            _layout.Add((r, n));

            if (inner.Width > 54 && inner.Height > 22)
            {
                var name = new FormattedText(n.Name, CultureInfo.CurrentUICulture, FlowDirection.LeftToRight, typeface, 12, Brushes.White, dpi)
                {
                    MaxTextWidth = inner.Width - 12,
                    MaxLineCount = 1,
                    Trimming = TextTrimming.CharacterEllipsis
                };
                dc.DrawText(name, new Point(inner.X + 6, inner.Y + 4));
                if (inner.Height > 40)
                {
                    var size = new FormattedText(n.SizeText, CultureInfo.CurrentUICulture, FlowDirection.LeftToRight, typeface, 11,
                        new SolidColorBrush(Color.FromArgb(0xC0, 0xFF, 0xFF, 0xFF)), dpi) { MaxTextWidth = inner.Width - 12, MaxLineCount = 1 };
                    dc.DrawText(size, new Point(inner.X + 6, inner.Y + 20));
                }
            }
        }
    }

    private static Color Lighten(Color c, double f) => Color.FromRgb((byte)(c.R + (255 - c.R) * f), (byte)(c.G + (255 - c.G) * f), (byte)(c.B + (255 - c.B) * f));
    private static Color Darken(Color c, double f) => Color.FromRgb((byte)(c.R * (1 - f)), (byte)(c.G * (1 - f)), (byte)(c.B * (1 - f)));

    /// <summary>Algoritmo "squarified" (Bruls, Huizing e van Wijk): retângulos o mais próximos possível de quadrados.</summary>
    private static List<Rect> Squarify(List<double> areas, Rect bounds)
    {
        var result = new List<Rect>(areas.Count);
        var r = bounds;
        var i = 0;
        while (i < areas.Count)
        {
            var side = Math.Min(r.Width, r.Height);
            if (side <= 0) { while (i++ < areas.Count) result.Add(Rect.Empty); break; }
            var row = new List<double> { areas[i++] };
            while (i < areas.Count)
            {
                var candidate = new List<double>(row) { areas[i] };
                if (Worst(candidate, side) <= Worst(row, side)) { row = candidate; i++; }
                else break;
            }
            var sum = row.Sum();
            if (r.Width >= r.Height)
            {
                var w = sum / r.Height;
                var y = r.Y;
                foreach (var a in row) { var h = a / w; result.Add(new Rect(r.X, y, w, h)); y += h; }
                r = new Rect(r.X + w, r.Y, Math.Max(0, r.Width - w), r.Height);
            }
            else
            {
                var h = sum / r.Width;
                var x = r.X;
                foreach (var a in row) { var w = a / h; result.Add(new Rect(x, r.Y, w, h)); x += w; }
                r = new Rect(r.X, r.Y + h, r.Width, Math.Max(0, r.Height - h));
            }
        }
        return result;
    }

    private static double Worst(List<double> row, double side)
    {
        var sum = row.Sum();
        var max = row.Max();
        var min = row.Min();
        var s2 = side * side;
        var sum2 = sum * sum;
        return Math.Max(s2 * max / sum2, sum2 / (s2 * min));
    }

    private DiskNode? HitTest(Point p) => _layout.FirstOrDefault(l => l.Rect.Contains(p)).Node;

    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);
        var n = HitTest(e.GetPosition(this));
        if (ReferenceEquals(n, _hover)) return;
        _hover = n;
        _tip.Content = n is null ? null : n.Name + "\n" + n.SizeText + " • " + n.PercentText + (n.IsDirectory && !n.IsAggregate ? "\n" + n.Detail + "\nDuplo clique para abrir" : "");
        _tip.IsOpen = n is not null;
        InvalidateVisual();
    }

    protected override void OnMouseLeave(MouseEventArgs e)
    {
        base.OnMouseLeave(e);
        _hover = null;
        _tip.IsOpen = false;
        InvalidateVisual();
    }

    protected override void OnMouseLeftButtonDown(MouseButtonEventArgs e)
    {
        base.OnMouseLeftButtonDown(e);
        var n = HitTest(e.GetPosition(this));
        if (n is null) return;
        if (e.ClickCount >= 2)
        {
            _tip.IsOpen = false;
            if (OpenCommand?.CanExecute(n) == true) OpenCommand.Execute(n);
        }
        else SelectedNode = n;
        e.Handled = true;
    }

    protected override void OnRenderSizeChanged(SizeChangedInfo sizeInfo)
    {
        base.OnRenderSizeChanged(sizeInfo);
        InvalidateVisual();
    }
}

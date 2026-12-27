using System.Windows;
using System.Windows.Automation.Peers;
using System.Windows.Automation.Provider;
using System.Windows.Media;
using System.Windows.Media.Animation;

namespace LiberaEspaco.Views.Controls;

/// <summary>
/// Medidor circular com o valor escrito no meio. Sweep 360 é um anel completo (porcentagens); menos que isso é um arco
/// aberto embaixo (temperatura). Sem valor (NaN) desenha só a trilha e o texto.
/// </summary>
public sealed class RingGauge : FrameworkElement
{
    private static DependencyProperty Reg(string name, Type type, object? def, PropertyChangedCallback? changed = null)
        => DependencyProperty.Register(name, type, typeof(RingGauge), new FrameworkPropertyMetadata(def, FrameworkPropertyMetadataOptions.AffectsRender, changed));

    public static readonly DependencyProperty ValueProperty = Reg(nameof(Value), typeof(double), double.NaN, (d, _) => ((RingGauge)d).Animate());
    public static readonly DependencyProperty MaximumProperty = Reg(nameof(Maximum), typeof(double), 100.0, (d, _) => ((RingGauge)d).Animate());
    public static readonly DependencyProperty SweepProperty = Reg(nameof(Sweep), typeof(double), 360.0);
    public static readonly DependencyProperty ThicknessProperty = Reg(nameof(Thickness), typeof(double), 7.0);
    public static readonly DependencyProperty TextProperty = Reg(nameof(Text), typeof(string), "");
    public static readonly DependencyProperty StrokeProperty = Reg(nameof(Stroke), typeof(Brush), null);
    public static readonly DependencyProperty TrackProperty = Reg(nameof(Track), typeof(Brush), null);
    public static readonly DependencyProperty ForegroundProperty = Reg(nameof(Foreground), typeof(Brush), null);
    private static readonly DependencyProperty ShownProperty = Reg("Shown", typeof(double), 0.0);

    public double Value { get => (double)GetValue(ValueProperty); set => SetValue(ValueProperty, value); }
    public double Maximum { get => (double)GetValue(MaximumProperty); set => SetValue(MaximumProperty, value); }
    public double Sweep { get => (double)GetValue(SweepProperty); set => SetValue(SweepProperty, value); }
    public double Thickness { get => (double)GetValue(ThicknessProperty); set => SetValue(ThicknessProperty, value); }
    public string Text { get => (string)GetValue(TextProperty); set => SetValue(TextProperty, value); }
    public Brush? Stroke { get => (Brush?)GetValue(StrokeProperty); set => SetValue(StrokeProperty, value); }
    public Brush? Track { get => (Brush?)GetValue(TrackProperty); set => SetValue(TrackProperty, value); }
    public Brush? Foreground { get => (Brush?)GetValue(ForegroundProperty); set => SetValue(ForegroundProperty, value); }

    private static readonly Typeface Face = new(new FontFamily("Segoe UI Variable Text, Segoe UI"), FontStyles.Normal, FontWeights.SemiBold, FontStretches.Normal);

    /// <summary>Parte preenchida, de 0 a 1.</summary>
    internal static double Fraction(double value, double maximum)
        => double.IsFinite(value) && double.IsFinite(maximum) && maximum > 0 ? Math.Clamp(value / maximum, 0, 1) : 0;

    /// <summary>Ângulo inicial em graus, no sentido horário a partir do topo: o arco incompleto fica aberto embaixo.</summary>
    internal static double StartAngle(double sweep) => sweep >= 360 ? 0 : -sweep / 2;

    private void Animate()
    {
        var target = Fraction(Value, Maximum);
        if (!IsLoaded || !SystemParameters.ClientAreaAnimation)
        {
            BeginAnimation(ShownProperty, null);
            SetValue(ShownProperty, target);
            return;
        }
        BeginAnimation(ShownProperty, new DoubleAnimation(target, TimeSpan.FromMilliseconds(350)) { EasingFunction = new QuadraticEase { EasingMode = EasingMode.EaseOut } });
    }

    protected override void OnRender(DrawingContext dc)
    {
        var size = Math.Min(ActualWidth, ActualHeight);
        var radius = (size - Thickness) / 2;
        if (radius <= 0) return;
        var center = new Point(ActualWidth / 2, ActualHeight / 2);
        var sweep = Math.Clamp(Sweep, 1, 360);
        DrawArc(dc, Track, center, radius, sweep, sweep);
        DrawArc(dc, Stroke, center, radius, sweep, sweep * (double)GetValue(ShownProperty));

        if (string.IsNullOrEmpty(Text) || Foreground is null) return;
        // o texto encolhe até caber no miolo
        var room = 2 * radius - Thickness - 8;
        var font = size * 0.26;
        FormattedText text;
        do
        {
            text = new FormattedText(Text, System.Globalization.CultureInfo.CurrentUICulture, FlowDirection.LeftToRight, Face, font, Foreground, VisualTreeHelper.GetDpi(this).PixelsPerDip);
            font -= 1;
        } while (text.Width > room && font > 8);
        dc.DrawText(text, new Point(center.X - text.Width / 2, center.Y - text.Height / 2));
    }

    private void DrawArc(DrawingContext dc, Brush? brush, Point center, double radius, double sweep, double degrees)
    {
        if (brush is null || degrees < 0.5) return;
        var pen = new Pen(brush, Thickness) { StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round };
        if (degrees >= 359.9) { dc.DrawEllipse(null, pen, center, radius, radius); return; }
        Point At(double angle) => new(center.X + radius * Math.Sin(angle * Math.PI / 180), center.Y - radius * Math.Cos(angle * Math.PI / 180));
        var start = StartAngle(sweep);
        var g = new StreamGeometry();
        using (var c = g.Open())
        {
            c.BeginFigure(At(start), false, false);
            c.ArcTo(At(start + degrees), new Size(radius, radius), 0, degrees > 180, SweepDirection.Clockwise, true, false);
        }
        g.Freeze();
        dc.DrawGeometry(null, pen, g);
    }

    protected override AutomationPeer OnCreateAutomationPeer() => new Peer(this);

    /// <summary>Para leitores de tela, funciona como uma barra de progresso.</summary>
    private sealed class Peer(RingGauge owner) : FrameworkElementAutomationPeer(owner), IRangeValueProvider
    {
        private RingGauge Gauge => (RingGauge)Owner;
        protected override string GetClassNameCore() => nameof(RingGauge);
        protected override AutomationControlType GetAutomationControlTypeCore() => AutomationControlType.ProgressBar;
        protected override string GetItemStatusCore() => Gauge.Text;
        public override object? GetPattern(PatternInterface p) => p == PatternInterface.RangeValue && double.IsFinite(Gauge.Value) ? this : base.GetPattern(p);
        public bool IsReadOnly => true;
        public double LargeChange => double.NaN;
        public double SmallChange => double.NaN;
        public double Maximum => Gauge.Maximum;
        public double Minimum => 0;
        public double Value => Math.Clamp(Gauge.Value, 0, Gauge.Maximum);
        public void SetValue(double value) => throw new InvalidOperationException();
    }
}

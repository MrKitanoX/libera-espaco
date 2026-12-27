using System.Windows;
using System.Windows.Media;

namespace LiberaEspaco.Infrastructure;

/// <summary>Cores de estado dos controles, para um só modelo de botão servir a todas as variações (Themes/Styles.xaml).</summary>
public static class StateBrush
{
    public static readonly DependencyProperty HoverProperty =
        DependencyProperty.RegisterAttached("Hover", typeof(Brush), typeof(StateBrush), new FrameworkPropertyMetadata(null));
    public static readonly DependencyProperty PressedProperty =
        DependencyProperty.RegisterAttached("Pressed", typeof(Brush), typeof(StateBrush), new FrameworkPropertyMetadata(null));
    public static readonly DependencyProperty CheckedProperty =
        DependencyProperty.RegisterAttached("Checked", typeof(Brush), typeof(StateBrush), new FrameworkPropertyMetadata(null));

    public static Brush? GetHover(DependencyObject o) => (Brush?)o.GetValue(HoverProperty);
    public static void SetHover(DependencyObject o, Brush? value) => o.SetValue(HoverProperty, value);
    public static Brush? GetPressed(DependencyObject o) => (Brush?)o.GetValue(PressedProperty);
    public static void SetPressed(DependencyObject o, Brush? value) => o.SetValue(PressedProperty, value);
    public static Brush? GetChecked(DependencyObject o) => (Brush?)o.GetValue(CheckedProperty);
    public static void SetChecked(DependencyObject o, Brush? value) => o.SetValue(CheckedProperty, value);
}

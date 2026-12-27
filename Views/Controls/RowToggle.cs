using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using LiberaEspaco.Infrastructure;

namespace LiberaEspaco.Views.Controls;

/// <summary>Numa ListBox de <see cref="ICheckable"/>, clicar na linha ou apertar espaço marca e desmarca o item.</summary>
public static class RowToggle
{
    public static readonly DependencyProperty EnabledProperty = DependencyProperty.RegisterAttached(
        "Enabled", typeof(bool), typeof(RowToggle), new PropertyMetadata(false, OnChanged));

    public static bool GetEnabled(DependencyObject d) => (bool)d.GetValue(EnabledProperty);
    public static void SetEnabled(DependencyObject d, bool value) => d.SetValue(EnabledProperty, value);

    private static void OnChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is not ListBox list) return;
        list.MouseLeftButtonUp -= OnClick;
        list.PreviewKeyDown -= OnKey;
        if (e.NewValue is not true) return;
        list.MouseLeftButtonUp += OnClick; // botões e caixas de seleção já tratam o próprio clique, que não chega aqui
        list.PreviewKeyDown += OnKey;
    }

    private static void OnClick(object sender, MouseButtonEventArgs e)
    {
        if (e.OriginalSource is DependencyObject source && ItemsControl.ContainerFromElement((ListBox)sender, source) is ListBoxItem { DataContext: ICheckable item }) Toggle(item);
    }

    private static void OnKey(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Space || e.OriginalSource is not ListBoxItem { DataContext: ICheckable item }) return;
        Toggle(item);
        e.Handled = true;
    }

    private static void Toggle(ICheckable item)
    {
        if (item.CanCheck) item.IsSelected = !item.IsSelected;
    }
}

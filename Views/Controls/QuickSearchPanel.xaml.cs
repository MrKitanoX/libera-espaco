using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Threading;
using LiberaEspaco.ViewModels;

namespace LiberaEspaco.Views.Controls;

/// <summary>Busca rápida sobreposta à janela (Ctrl+K). O teclado fica sempre na caixa de texto; as setas movem a seleção da lista.</summary>
public partial class QuickSearchPanel : UserControl
{
    private IInputElement? _focusBefore;

    public QuickSearchPanel()
    {
        InitializeComponent();
        IsVisibleChanged += (_, _) =>
        {
            if (IsVisible)
            {
                _focusBefore = Keyboard.FocusedElement;
                Dispatcher.BeginInvoke(DispatcherPriority.Input, () => Box.Focus());
            }
            else if (_focusBefore is UIElement { IsVisible: true } previous) previous.Focus();
        };
    }

    private QuickSearchViewModel? Vm => DataContext as QuickSearchViewModel;

    private void Box_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        switch (e.Key)
        {
            case Key.Down: Vm?.Move(1); break;
            case Key.Up: Vm?.Move(-1); break;
            case Key.Enter: Vm?.Accept(); break;
            case Key.Escape: Vm?.CloseCommand.Execute(null); break;
            default: return;
        }
        e.Handled = true;
    }

    private void List_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (List.SelectedItem is { } item) List.ScrollIntoView(item);
    }

    private void List_MouseUp(object sender, MouseButtonEventArgs e)
    {
        if (e.OriginalSource is DependencyObject d && ItemsControl.ContainerFromElement(List, d) is ListBoxItem { DataContext: NavItem item }) Vm?.Accept(item);
    }

    private void Backdrop_MouseDown(object sender, MouseButtonEventArgs e) => Vm?.CloseCommand.Execute(null);
    private void Card_MouseDown(object sender, MouseButtonEventArgs e) => e.Handled = true;
}

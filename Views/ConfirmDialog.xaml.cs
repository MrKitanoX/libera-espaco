using System.Windows;
using System.Windows.Input;
using System.Windows.Media;

namespace LiberaEspaco.Views;

public partial class ConfirmDialog : Window
{
    private ConfirmDialog()
    {
        InitializeComponent();
        MouseLeftButtonDown += (_, e) => { if (e.ButtonState == MouseButtonState.Pressed) DragMove(); };
    }

    /// <summary>Mostra um diálogo modal temático. Retorna true se o usuário confirmou.</summary>
    public static bool Show(Window? owner, string title, string message, string confirmText, bool danger = false, bool info = false, string? cancelText = null)
    {
        var dlg = new ConfirmDialog();
        if (owner is not null && owner.IsLoaded) dlg.Owner = owner;
        else dlg.WindowStartupLocation = WindowStartupLocation.CenterScreen;

        dlg.TitleText.Text = title;
        dlg.MessageText.Text = message;
        dlg.OkButton.Content = confirmText;
        if (cancelText is not null) dlg.CancelButton.Content = cancelText;

        if (danger)
        {
            dlg.OkButton.Style = (Style)dlg.FindResource("DangerButton");
            dlg.IconGlyph.Text = "";
            dlg.IconGlyph.Foreground = (Brush)dlg.FindResource("DangerBrush");
            dlg.IconBadge.Background = (Brush)dlg.FindResource("DangerSoftBrush");
        }
        else if (info)
        {
            dlg.CancelButton.Visibility = Visibility.Collapsed;
            dlg.IconGlyph.Text = "";
        }
        else
        {
            dlg.IconGlyph.Text = "";
        }

        return dlg.ShowDialog() == true;
    }

    private void Ok_Click(object sender, RoutedEventArgs e) { DialogResult = true; Close(); }
    private void Cancel_Click(object sender, RoutedEventArgs e) { DialogResult = false; Close(); }
}

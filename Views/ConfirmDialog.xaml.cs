using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using LiberaEspaco.Services;

namespace LiberaEspaco.Views;

public partial class ConfirmDialog : Window
{
    private ConfirmDialog()
    {
        InitializeComponent();
        MouseLeftButtonDown += (_, e) => { if (e.ButtonState == MouseButtonState.Pressed) DragMove(); };
    }

    /// <summary>
    /// Pergunta "Tem certeza?" antes de uma ação. Com a caixa "Não mostrar este aviso novamente" marcada e a ação
    /// confirmada, a mesma pergunta (identificada por <paramref name="key"/>) deixa de aparecer: Ask passa a responder sim.
    /// Os avisos podem ser reativados em Configurações.
    /// </summary>
    public static bool Ask(string key, string title, string message, string confirmText, bool danger = false, string? cancelText = null)
    {
        if (SettingsService.Current.SuppressedConfirmations.Contains(key))
        {
            Log.Info("Confirmação \"" + key + "\" respondida automaticamente (aviso desativado pelo usuário).");
            return true;
        }
        var dlg = Build(Application.Current?.MainWindow, title, message + "\n\n" + L.T("Tem certeza de que deseja continuar?"), confirmText, danger, info: false, cancelText);
        dlg.DontAskBox.Visibility = Visibility.Visible;
        var ok = dlg.ShowDialog() == true;
        if (ok && dlg.DontAskBox.IsChecked == true)
        {
            SettingsService.Current.SuppressedConfirmations.Add(key);
            SettingsService.Save();
        }
        return ok;
    }

    /// <summary>Diálogo simples (aviso ou escolha entre duas opções), sem a opção de não mostrar mais.</summary>
    public static bool Show(Window? owner, string title, string message, string confirmText, bool danger = false, bool info = false, string? cancelText = null)
        => Build(owner, title, message, confirmText, danger, info, cancelText).ShowDialog() == true;

    private static ConfirmDialog Build(Window? owner, string title, string message, string confirmText, bool danger, bool info, string? cancelText)
    {
        var dlg = new ConfirmDialog();
        if (owner is not null && owner.IsVisible) dlg.Owner = owner;
        else
        {
            // janela guardada perto do relógio: o aviso precisa aparecer sozinho e por cima
            dlg.WindowStartupLocation = WindowStartupLocation.CenterScreen;
            dlg.ShowInTaskbar = true;
            dlg.Topmost = true;
        }

        dlg.TitleText.Text = Translate(title);
        dlg.MessageText.Text = message;
        dlg.OkText.Text = Translate(confirmText);
        dlg.CancelButton.Content = cancelText ?? L.T("Cancelar");

        if (danger)
        {
            dlg.OkButton.Style = (Style)dlg.FindResource("DangerButton");
            // ação destrutiva: Enter não confirma por engano
            dlg.OkButton.IsDefault = false;
            dlg.CancelButton.IsDefault = true;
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
        return dlg;
    }

    /// <summary>Quem chama pode mandar o texto em português ou já traduzido.</summary>
    internal static string Translate(string text) => L.IsEnglish && L.English.TryGetValue(text, out var en) ? en : text;

    private void Ok_Click(object sender, RoutedEventArgs e) { DialogResult = true; Close(); }
    private void Cancel_Click(object sender, RoutedEventArgs e) { DialogResult = false; Close(); }
}

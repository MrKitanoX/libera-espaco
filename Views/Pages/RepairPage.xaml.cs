using System.Windows.Controls;

namespace LiberaEspaco.Views.Pages;

public partial class RepairPage : UserControl
{
    public RepairPage() => InitializeComponent();

    /// <summary>Acompanha a saída, a não ser que a pessoa tenha rolado para cima para ler.</summary>
    private void Output_TextChanged(object sender, TextChangedEventArgs e)
    {
        var box = (TextBox)sender;
        if (box.VerticalOffset + box.ViewportHeight >= box.ExtentHeight - 60 || box.VerticalOffset == 0) box.ScrollToEnd();
    }
}

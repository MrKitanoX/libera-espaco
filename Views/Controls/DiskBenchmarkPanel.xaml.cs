using System.Windows.Controls;
using LiberaEspaco.ViewModels;

namespace LiberaEspaco.Views.Controls;

/// <summary>Painel independente: cria o próprio ViewModel e só lê as unidades quando aparece.</summary>
public partial class DiskBenchmarkPanel : UserControl
{
    public DiskBenchmarkPanel()
    {
        InitializeComponent();
        DataContext = new DiskBenchmarkViewModel();
        IsVisibleChanged += (_, _) => { if (IsVisible) (DataContext as DiskBenchmarkViewModel)?.EnsureLoaded(); };
    }
}

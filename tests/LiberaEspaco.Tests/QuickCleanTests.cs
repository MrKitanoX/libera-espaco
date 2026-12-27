using LiberaEspaco.Services;
using LiberaEspaco.ViewModels;
using Xunit;

namespace LiberaEspaco.Tests;

public class QuickCleanTests
{
    [Fact]
    public void Limpeza_rapida_so_leva_o_recomendado()
    {
        var all = CleanupService.BuildCategories();
        foreach (var c in all) c.SizeBytes = 1000;
        var quick = CleanupViewModel.QuickCategories(all);
        Assert.NotEmpty(quick);
        Assert.All(quick, c => Assert.True(c.DefaultSelected && c.Warning.Length == 0 && c.IsAvailable));
        Assert.DoesNotContain(quick, c => c.Group == L.T(CleanupService.GroupPrivacy));

        foreach (var c in all) c.SizeBytes = 0;
        Assert.Empty(CleanupViewModel.QuickCategories(all));
    }

    [Fact]
    public void Icone_perto_do_relogio_vem_desligado() => Assert.False(new AppSettings().TrayIcon);
}

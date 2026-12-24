using System.Text.RegularExpressions;
using LiberaEspaco.Models;
using LiberaEspaco.Services;
using LiberaEspaco.ViewModels;
using Xunit;

namespace LiberaEspaco.Tests;

public class UninstallTests
{
    private const string Exe = @"C:\Program Files\App\unins000.exe";
    private static readonly InstalledApp Inno = new() { Name = "App", UninstallString = "\"" + Exe + "\"" };
    private static readonly InstalledApp Msi = new() { Name = "Msi", UninstallString = "MsiExec.exe /X{12345678-ABCD-1234-ABCD-1234567890AB}", IsWindowsInstaller = true };
    private static readonly InstalledApp Store = new() { Name = "Loja", Kind = AppKind.StoreApp };

    [Theory]
    [InlineData(0, false, UninstallResult.Removed)]
    [InlineData(1603, true, UninstallResult.StillInstalled)] // falha geral do MSI: nada saiu
    [InlineData(0, true, UninstallResult.StillInstalled)]
    [InlineData(1602, true, UninstallResult.Cancelled)]
    [InlineData(3010, true, UninstallResult.Removed)]
    [InlineData(1605, true, UninstallResult.Removed)]
    public void Classify_msi(int code, bool registered, UninstallResult expected)
        => Assert.Equal(expected, UninstallService.Classify(Msi, code, registered, _ => false));

    [Theory]
    [InlineData(0, true, true, UninstallResult.StillInstalled)]  // desistiu na janela do desinstalador
    [InlineData(0, true, false, UninstallResult.Removed)]        // saiu, mas esqueceu a chave
    [InlineData(1, false, false, UninstallResult.Removed)]       // código estranho, mas saiu
    [InlineData(2, true, true, UninstallResult.StillInstalled)]
    public void Classify_exe(int code, bool registered, bool exeExists, UninstallResult expected)
        => Assert.Equal(expected, UninstallService.Classify(Inno, code, registered, p => { Assert.Equal(Exe, p); return exeExists; }));

    [Fact]
    public void Classify_store_usa_o_codigo_do_powershell()
    {
        Assert.Equal(UninstallResult.Removed, UninstallService.Classify(Store, 0, false, _ => false));
        Assert.Equal(UninstallResult.StillInstalled, UninstallService.Classify(Store, 1, false, _ => false));
    }

    [Fact]
    public async Task RunAsync_sem_desinstalador_nao_inicia()
    {
        var broken = new InstalledApp { Name = "Quebrado", UninstallString = @"C:\nao-existe-liberaespaco\uninst.exe" };
        Assert.Equal(UninstallResult.NotStarted, (await UninstallService.RunAsync(broken, false, default)).Result);
    }

    [Fact]
    public void Marcar_todos_alcanca_so_os_visiveis_e_nunca_o_proprio_app()
    {
        var vm = new MainViewModel();
        foreach (var n in new[] { "Alfa Um", "Alfa Dois", "Beta", "LiberaEspaço" }) vm.Apps.Add(new InstalledApp { Name = n });
        string[] Checked() => vm.Apps.Where(a => a.IsChecked).Select(a => a.Name).ToArray();

        vm.SearchText = "alfa";
        Assert.False(vm.AllVisibleChecked);
        vm.AllVisibleChecked = true;
        Assert.Equal(["Alfa Um", "Alfa Dois"], Checked());
        Assert.True(vm.AllVisibleChecked);

        vm.SearchText = "";
        Assert.Null(vm.AllVisibleChecked);
        vm.AllVisibleChecked = false; // é o que o WPF manda ao clicar numa caixa parcial
        Assert.Equal(["Alfa Um", "Alfa Dois", "Beta"], Checked());
        Assert.True(vm.AllVisibleChecked);
        Assert.Equal(3, vm.CheckedCount);

        vm.AllVisibleChecked = false;
        Assert.Empty(Checked());
    }

    [Fact]
    public void Textos_do_lote_tem_traducao()
    {
        var en = L.LoadEnglishDictionary();
        string[] same = ["Remove-AppxPackage ", "LiberaEspaço ", "dd/MM HH:mm"]; // iguais nos dois idiomas
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "LiberaEspaco.csproj"))) dir = dir.Parent;
        Assert.NotNull(dir);
        var missing = new[] { @"ViewModels\MainViewModel.cs", @"Services\UninstallService.cs" }
            .SelectMany(f => Regex.Matches(File.ReadAllText(Path.Combine(dir.FullName, f)), @"L\.(?:[TF]\(|P\([^""]*)""((?:[^""\\]|\\.)*)""(?:, ""((?:[^""\\]|\\.)*)"")?"))
            .SelectMany(m => new[] { m.Groups[1].Value, m.Groups[2].Value })
            .Select(Regex.Unescape).Where(s => s.Length > 0 && !same.Contains(s) && !en.ContainsKey(s)).Distinct().ToList();
        Assert.True(missing.Count == 0, "Sem tradução: " + string.Join(" | ", missing));
    }
}

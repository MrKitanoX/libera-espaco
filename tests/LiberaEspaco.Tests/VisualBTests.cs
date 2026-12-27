using System.Text.RegularExpressions;
using LiberaEspaco.Models;
using LiberaEspaco.Services;
using LiberaEspaco.ViewModels;
using Xunit;

namespace LiberaEspaco.Tests;

public class VisualBTests
{
    [Fact]
    public void Csv_escapa_separador_aspas_e_quebra_de_linha()
    {
        var csv = ProgramListExport.ToCsv([new InstalledApp { Name = "A; \"B\"\r\nC", Version = "1.0", Publisher = "X" }], ";");
        Assert.StartsWith("\"A; \"\"B\"\" C\";1.0;X;", csv.Split("\r\n")[1]);
    }

    [Fact]
    public void Csv_deixa_vazio_o_que_o_programa_nao_informa()
    {
        var cells = ProgramListExport.ToCsv([new InstalledApp { Name = "A" }], ";").Split("\r\n")[1].Split(';');
        Assert.Equal(7, cells.Length);
        Assert.Equal("", cells[3]); // tamanho
        Assert.Equal("", cells[4]); // data
    }

    [Theory]
    [InlineData("=1+1")]
    [InlineData("+x")]
    [InlineData("-x")]
    [InlineData("@x")]
    public void Csv_nao_deixa_nome_virar_formula(string name)
        => Assert.StartsWith("'" + name + ";", ProgramListExport.ToCsv([new InstalledApp { Name = name }], ";").Split("\r\n")[1]);

    [Fact]
    public void Exportar_escolhe_o_formato_pela_extensao()
    {
        using var dir = new TestSetup.TempFolder();
        var apps = new[] { new InstalledApp { Name = "Ação", Version = "2" } };
        var csv = Path.Combine(dir.Path, "a.csv");
        var txt = Path.Combine(dir.Path, "a.txt");
        ProgramListExport.Save(csv, apps);
        ProgramListExport.Save(txt, apps);
        Assert.Equal([0xEF, 0xBB, 0xBF], File.ReadAllBytes(csv)[..3]); // BOM: o Excel precisa dele
        Assert.Contains("Ação  •  2", File.ReadAllText(txt));
    }

    [Fact]
    public void Atualizacoes_marcar_todos_tem_tres_estados_e_ignora_os_concluidos()
    {
        var vm = new UpdatesViewModel();
        UpdateItem a = new() { Name = "A" }, b = new() { Name = "B" }, done = new() { Name = "C", IsSelected = false, Done = true };
        vm.Items.Add(a); vm.Items.Add(b); vm.Items.Add(done);
        Assert.True(vm.AllSelected);
        b.IsSelected = false;
        Assert.Null(vm.AllSelected);
        vm.AllSelected = false; // é o que o WPF manda ao clicar numa caixa parcial: deve marcar o resto
        Assert.True(a.IsSelected && b.IsSelected);
        vm.AllSelected = false;
        Assert.False(a.IsSelected || b.IsSelected);
        Assert.False(done.IsSelected);
    }

    [Fact]
    public void Inicializacao_filtra_e_avisa_quando_nada_corresponde()
    {
        var vm = new StartupViewModel();
        vm.Items.Add(new StartupItem { Name = "Ligado", IsEnabled = true });
        vm.Items.Add(new StartupItem { Name = "Desligado" });
        vm.Filter = StartupFilter.Enabled;
        Assert.Equal(["Ligado"], vm.ItemsView.Cast<StartupItem>().Select(i => i.Name));
        vm.SearchText = "nada disso";
        Assert.True(vm.IsListEmpty);
        vm.ClearFiltersCommand.Execute(null);
        Assert.False(vm.IsListEmpty);
        Assert.Equal(2, vm.ItemsView.Cast<object>().Count());
    }

    [Fact]
    public void Programas_limpar_filtros_volta_a_mostrar_tudo()
    {
        var vm = new MainViewModel();
        vm.Apps.Add(new InstalledApp { Name = "Alfa", UninstallString = "msiexec /x {1}" });
        vm.Filter = FilterMode.Store;
        vm.SearchText = "zzz";
        vm.ClearFiltersCommand.Execute(null);
        Assert.Equal(FilterMode.All, vm.Filter);
        Assert.Single(vm.AppsView.Cast<object>());
    }

    [Fact]
    public void Sobre_lista_as_paginas_novas_e_diz_quando_usa_a_internet()
    {
        var vm = new AboutViewModel();
        var titles = vm.Features.Select(f => f.Title).ToList();
        foreach (var t in new[] { "Internet", "Saúde dos discos", "Meu computador", "Reparo do Windows", "Drivers antigos" })
            Assert.Contains(L.T(t), titles);
        Assert.Contains(vm.Principles, p => p.Contains("GitHub") && p.Contains("winget") && p.Contains("Cloudflare"));
    }

    /// <summary>Toda chave das páginas e dos view models deste módulo precisa existir em inglês.</summary>
    [Fact]
    public void Textos_das_paginas_tem_traducao()
    {
        var en = L.LoadEnglishDictionary();
        string[] same = ["LiberaEspaço ", "dd/MM HH:mm"]; // iguais nos dois idiomas
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "LiberaEspaco.csproj"))) dir = dir.Parent;
        Assert.NotNull(dir);
        string Read(string f) => File.ReadAllText(Path.Combine(dir.FullName, f));

        var keys = new List<string>();
        foreach (var p in new[] { "Programs", "Startup", "Updates", "Extras", "Backups", "Settings", "About" }.Select(p => $@"Views\Pages\{p}Page.xaml").Concat([@"Views\ConfirmDialog.xaml", @"Views\Controls\BusyOverlay.xaml"]))
            keys.AddRange(Regex.Matches(Read(p), @"\{l:T '((?:[^'\\]|\\.)*)'\}").Select(m => System.Net.WebUtility.HtmlDecode(m.Groups[1].Value)));
        foreach (var f in new[] { @"ViewModels\StartupViewModel.cs", @"ViewModels\SettingsViewModel.cs", @"ViewModels\AboutViewModel.cs", @"Services\ProgramListExport.cs" })
            keys.AddRange(Regex.Matches(Read(f), @"L\.(?:[TF]\(|P\([^""]*)""((?:[^""\\]|\\.)*)""(?:, ""((?:[^""\\]|\\.)*)"")?")
                .SelectMany(m => new[] { m.Groups[1].Value, m.Groups[2].Value }).Select(Regex.Unescape));

        Assert.True(keys.Count > 150);
        var missing = keys.Where(k => k.Length > 0 && !same.Contains(k) && !en.ContainsKey(k)).Distinct().ToList();
        Assert.True(missing.Count == 0, "Sem tradução: " + string.Join(" | ", missing));
    }
}

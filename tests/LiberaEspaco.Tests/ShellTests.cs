using System.Globalization;
using System.Xml.Linq;
using LiberaEspaco.Infrastructure;
using LiberaEspaco.Services;
using LiberaEspaco.ViewModels;
using Xunit;

namespace LiberaEspaco.Tests;

/// <summary>Moldura do app: busca rápida, posição da janela, instância única, F5, aviso ao fechar e contraste das paletas.</summary>
public class ShellTests
{
    private static readonly List<NavItem> Pages = new Navigation().All.ToList();
    private static List<string> Find(string q) => PageFilter.Filter(Pages, q).Select(p => p.Key).ToList();

    // ------------------------------------------------------------------------------------------------ busca

    [Theory]
    [InlineData("saude", "saude")]
    [InlineData("SAÚDE", "saude")]
    [InlineData("inicializacao", "inicializacao")]
    [InlineData("speed test", "internet")]
    [InlineData("sfc", "reparo")]
    [InlineData("disk health", "saude")]
    [InlineData("  arquivos   grandes ", "grandes")]
    [InlineData("idioma", "configuracoes")]
    public void Busca_ignora_acentos_e_maiusculas_e_usa_palavras_chave(string query, string expected) => Assert.Equal(expected, Find(query)[0]);

    [Fact]
    public void Busca_vazia_mostra_todas_na_ordem_do_menu() => Assert.Equal(Pages.Select(p => p.Key), Find("  "));

    [Fact]
    public void Busca_exige_todas_as_palavras()
    {
        Assert.Empty(Find("disco zzz"));
        Assert.Empty(Find("xyz"));
    }

    [Fact]
    public void Titulo_vem_antes_de_palavra_chave()
    {
        var r = Find("inicia");
        Assert.Equal("inicializacao", r[0]);
        Assert.Equal("disco", Find("disco")[0]);
    }

    [Fact]
    public void Setas_dao_a_volta_e_enter_abre_a_selecionada()
    {
        string? opened = null;
        var vm = new QuickSearchViewModel(Pages, k => opened = k);
        vm.Show();
        Assert.True(vm.IsOpen);
        vm.Move(-1);
        Assert.Equal(Pages[^1], vm.Selected);
        vm.Move(1);
        Assert.Equal(Pages[0], vm.Selected);
        vm.Query = "zzz";
        vm.Move(1);
        vm.Accept();
        Assert.True(vm.IsEmpty && vm.IsOpen && opened is null);
        vm.Query = "drivers";
        vm.Accept();
        Assert.Equal("drivers", opened);
        Assert.False(vm.IsOpen);
    }

    [Fact]
    public void Paginas_do_menu_nao_se_repetem() => Assert.Equal(Pages.Count, Pages.Select(p => p.Key).Distinct().Count());

    // ------------------------------------------------------------------------------------------------ posição da janela

    private static readonly ScreenArea[] TwoScreens = [new(0, 0, 1920, 1040), new(-2560, 0, 0, 1400)];
    private static SavedWindow Win(int x, int y, int w = 1400, int h = 860, bool max = false) => new() { Left = x, Top = y, Width = w, Height = h, Maximized = max };

    [Fact]
    public void Posicao_visivel_e_mantida()
    {
        var r = WindowPlacement.Fit(Win(-2400, 100, max: true), TwoScreens);
        Assert.NotNull(r);
        Assert.Equal((-2400, 100, 1400, 860, true), (r.Left, r.Top, r.Width, r.Height, r.Maximized));
    }

    [Fact]
    public void Posicao_de_monitor_desligado_e_descartada()
    {
        Assert.Null(WindowPlacement.Fit(Win(-2400, 100), [TwoScreens[0]]));
        Assert.Null(WindowPlacement.Fit(Win(100, -200), TwoScreens));                // barra de título acima da tela
        Assert.Null(WindowPlacement.Fit(Win(1900, 100), [TwoScreens[0]]));           // sobra só uma beirada
        Assert.Null(WindowPlacement.Fit(Win(100, 100), []));
        Assert.Null(WindowPlacement.Fit(null, TwoScreens));
        Assert.Null(WindowPlacement.Fit(Win(100, 100, 0, 0), TwoScreens));
    }

    [Fact]
    public void Tamanho_maior_que_o_monitor_e_reduzido()
    {
        var r = WindowPlacement.Fit(Win(0, 0, 3000, 2000), [TwoScreens[0]]);
        Assert.Equal((1920, 1040), (r!.Width, r.Height));
    }

    // ------------------------------------------------------------------------------------------------ instância única

    [Fact]
    public void Instancia_unica_e_por_usuario_e_pasta_de_dados()
    {
        var id = SingleInstance.BuildId("S-1-5-21-1", @"C:\Dados\LiberaEspaco");
        Assert.Equal(id, SingleInstance.BuildId("S-1-5-21-1", @"c:\dados\LIBERAESPACO\"));
        Assert.NotEqual(id, SingleInstance.BuildId("S-1-5-21-2", @"C:\Dados\LiberaEspaco"));
        Assert.NotEqual(id, SingleInstance.BuildId("S-1-5-21-1", @"D:\Portable\data"));
        Assert.Matches("^[0-9A-F]{24}$", id);
    }

    [Fact]
    public void Segunda_instancia_e_recusada_ate_a_primeira_liberar()
    {
        Assert.True(SingleInstance.TryAcquire());
        try { Assert.False(SingleInstance.TryAcquire()); }
        finally { SingleInstance.Release(); }
        Assert.True(SingleInstance.TryAcquire());
        SingleInstance.Release();
    }

    // ------------------------------------------------------------------------------------------------ F5 e fechar

    private sealed class RefreshPage(bool enabled) { public int Runs; public RelayCommand RefreshCommand => new(() => Runs++, () => enabled); }
    private sealed class ReloadPage { public int Runs; public RelayCommand ReloadCommand => new(() => Runs++); }

    [Fact]
    public void F5_usa_o_comando_de_atualizar_da_pagina()
    {
        var a = new RefreshPage(true);
        var b = new ReloadPage();
        var busy = new RefreshPage(false);
        Assert.True(ShellViewModel.TryRefresh(a));
        Assert.True(ShellViewModel.TryRefresh(b));
        Assert.False(ShellViewModel.TryRefresh(busy));
        Assert.False(ShellViewModel.TryRefresh(new object()));
        Assert.Equal((1, 1, 0), (a.Runs, b.Runs, busy.Runs));
    }

    private sealed class WorkPage(Task gate) : PageViewModel
    {
        protected override Task OnFirstShowAsync() => LoadAsync();
        private async Task LoadAsync() { await Task.Yield(); await RunBusyAsync("Lendo", _ => gate); }
        public Task Work(bool readOnly) => RunBusyAsync("Apagando", _ => gate, readOnly);
    }

    [Fact]
    public async Task Fechar_so_avisa_de_trabalho_que_altera_algo()
    {
        var gate = new TaskCompletionSource();
        var loading = new WorkPage(gate.Task);
        loading.EnsureLoaded();
        for (var i = 0; i < 100 && !loading.IsBusy; i++) await Task.Delay(20);
        Assert.True(loading.IsBusy);
        Assert.False(loading.WarnBeforeClosing);

        var writing = new WorkPage(gate.Task);
        var work = writing.Work(readOnly: false);
        Assert.True(writing.WarnBeforeClosing);
        var reading = new WorkPage(gate.Task);
        var read = reading.Work(readOnly: true);
        Assert.False(reading.WarnBeforeClosing);

        gate.SetResult();
        await work;
        await read;
        Assert.False(writing.WarnBeforeClosing);
    }

    // ------------------------------------------------------------------------------------------------ paletas

    private static string Root([System.Runtime.CompilerServices.CallerFilePath] string file = "") => Path.GetFullPath(Path.Combine(Path.GetDirectoryName(file)!, "..", ".."));

    private static Dictionary<string, string> Palette(string name)
    {
        XNamespace x = "http://schemas.microsoft.com/winfx/2006/xaml";
        var doc = XDocument.Load(Path.Combine(Root(), "Themes", "Palette." + name + ".xaml")).Root!.Elements().ToList();
        var colors = doc.Where(e => e.Name.LocalName == "Color").ToDictionary(e => (string)e.Attribute(x + "Key")!, e => e.Value.Trim());
        return doc.Where(e => e.Name.LocalName == "SolidColorBrush").ToDictionary(e => (string)e.Attribute(x + "Key")!, e =>
        {
            var c = (string)e.Attribute("Color")!;
            return c.StartsWith('#') ? c : colors[c["{StaticResource ".Length..^1]];
        });
    }

    private static double Contrast(string a, string b)
    {
        static double Lum(string hex)
        {
            var v = Enumerable.Range(0, 3).Select(i => int.Parse(hex.AsSpan(1 + i * 2, 2), NumberStyles.HexNumber) / 255.0)
                .Select(c => c <= 0.04045 ? c / 12.92 : Math.Pow((c + 0.055) / 1.055, 2.4)).ToArray();
            return 0.2126 * v[0] + 0.7152 * v[1] + 0.0722 * v[2];
        }
        var (x, y) = (Lum(a), Lum(b));
        return (Math.Max(x, y) + 0.05) / (Math.Min(x, y) + 0.05);
    }

    [Fact]
    public void Paletas_tem_as_mesmas_chaves() => Assert.Equal(Palette("Dark").Keys.Order(), Palette("Light").Keys.Order());

    [Theory]
    [InlineData("Dark")]
    [InlineData("Light")]
    public void Texto_das_paletas_passa_no_contraste_AA(string name)
    {
        var p = Palette(name);
        var low = new List<string>();
        void Check(string text, string textHex, string back, double min)
        {
            var c = Contrast(textHex, p[back]);
            if (c < min) low.Add($"{text} em {back}: {c:0.00}");
        }
        string[] texts = ["TextBrush", "TextDimBrush", "AccentHoverBrush", "DangerBrush", "WarnBrush", "OkBrush", "InfoBrush", "LowBrush", "HighBrush", "MediumBrush"];
        string[] backs = ["BgBrush", "SurfaceBrush", "Surface2Brush", "Surface3Brush", "InsetBrush", "ChipBrush", "ControlBrush", "PopupBrush"];
        foreach (var t in texts) foreach (var b in backs) Check(t, p[t], b, 4.5);
        foreach (var (t, b) in new[] { ("AccentHoverBrush", "AccentSoftBrush"), ("DangerBrush", "DangerSoftBrush"), ("WarnBrush", "WarnSoftBrush"), ("OkBrush", "OkSoftBrush"), ("InfoBrush", "InfoSoftBrush"), ("TextDimBrush", "AccentSoftBrush"), ("TextBrush", "PressedBrush") })
            Check(t, p[t], b, 4.5);
        foreach (var b in new[] { "AccentBrush", "AccentFillHoverBrush", "DangerFillBrush", "DangerFillHoverBrush" }) Check("branco", "#FFFFFF", b, 4.5);
        foreach (var b in new[] { "BgBrush", "SurfaceBrush" }) { Check("CheckBorderBrush", p["CheckBorderBrush"], b, 3); Check("FocusBrush", p["FocusBrush"], b, 3); }
        Assert.True(low.Count == 0, name + ": " + string.Join(" | ", low));
    }
}

using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using LiberaEspaco.Services;
using LiberaEspaco.ViewModels;
using LiberaEspaco.Views.Controls;
using Xunit;

namespace LiberaEspaco.Tests;

public class SpaceHistoryTests
{
    private const long GB = 1L << 30;
    private static readonly DateOnly Today = new(2026, 6, 30);

    private static List<SpaceSample> Series(int days, Func<int, double> freeGb, long totalGb = 500) =>
        Enumerable.Range(0, days).Select(i => new SpaceSample(Today.AddDays(i - days + 1), (long)(freeGb(i) * GB), totalGb * GB)).ToList();

    // ---------------------------------------------------------------- arquivo

    [Fact]
    public void Grava_uma_amostra_por_dia_e_atualiza_a_do_dia()
    {
        using var t = new TestSetup.TempFolder();
        var path = Path.Combine(t.Path, "h.json");
        SpaceHistoryService.Record([new("v1", "C:", 100 * GB, 500 * GB)], Today.AddDays(-1), path);
        SpaceHistoryService.Record([new("v1", "C:", 90 * GB, 500 * GB)], Today, path);
        SpaceHistoryService.Record([new("V1", "E:", 80 * GB, 500 * GB)], Today, path); // mesmo volume, outra letra

        var v = Assert.Single(SpaceHistoryService.Load(path)!);
        Assert.Equal("E:", v.Name);
        Assert.Equal([100 * GB, 80 * GB], v.Samples.Select(s => s.Free));
    }

    [Fact]
    public void Mudanca_pequena_no_mesmo_dia_vale_na_tela_mas_nao_regrava()
    {
        using var t = new TestSetup.TempFolder();
        var path = Path.Combine(t.Path, "h.json");
        SpaceHistoryService.Record([new("v1", "C:", 100 * GB, 500 * GB)], Today, path);
        var now = SpaceHistoryService.Record([new("v1", "C:", 100 * GB - 1000, 500 * GB)], Today, path);
        Assert.Equal(100 * GB - 1000, now["v1"][^1].Free);
        Assert.Equal(100 * GB, SpaceHistoryService.Load(path)![0].Samples[0].Free);
    }

    [Fact]
    public void Guarda_180_dias_e_ignora_amostras_do_futuro()
    {
        using var t = new TestSetup.TempFolder();
        var path = Path.Combine(t.Path, "h.json");
        foreach (var d in new[] { -180, -179, 5 })
            SpaceHistoryService.Record([new("v1", "C:", GB, 500 * GB)], Today.AddDays(d), path);
        var seen = SpaceHistoryService.Record([new("v1", "C:", GB, 500 * GB)], Today, path);
        Assert.Equal([Today], seen["v1"].Select(s => s.Date).Where(d => d >= Today));
        Assert.DoesNotContain(seen["v1"], s => s.Date <= Today.AddDays(-180));
    }

    [Theory]
    [InlineData("")]
    [InlineData("{ quebrado")]
    [InlineData("null")]
    [InlineData("[null, {\"id\":null}, {\"id\":\"x\",\"samples\":null}]")]
    [InlineData("[{\"id\":\"v1\",\"samples\":[null,{\"date\":\"2026-06-01\",\"free\":-5,\"total\":10},{\"date\":\"2026-06-02\",\"free\":20,\"total\":10}]}]")]
    public void Arquivo_corrompido_nao_derruba_e_volta_a_gravar(string content)
    {
        using var t = new TestSetup.TempFolder();
        var path = t.Write("h.json", content);
        var r = SpaceHistoryService.Record([new("v1", "C:", GB, 500 * GB)], Today, path);
        Assert.Single(r["v1"]);
        Assert.Single(SpaceHistoryService.Load(path)!.Single(v => v.Id == "v1").Samples);
    }

    [Fact]
    public void Arquivo_em_uso_nao_e_sobrescrito()
    {
        using var t = new TestSetup.TempFolder();
        var path = Path.Combine(t.Path, "h.json");
        SpaceHistoryService.Record([new("v1", "C:", GB, 500 * GB)], Today.AddDays(-1), path);
        using (new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Delete))
            Assert.Single(SpaceHistoryService.Record([new("v1", "C:", GB, 500 * GB)], Today, path)["v1"]);
        Assert.Equal(Today.AddDays(-1), Assert.Single(SpaceHistoryService.Load(path)![0].Samples).Date);
    }

    // ---------------------------------------------------------------- comparação

    [Fact]
    public void Compara_com_a_amostra_mais_proxima_de_sete_dias()
    {
        Assert.Null(SpaceTrend.Compare(Series(1, _ => 100)));
        Assert.Equal(new SpaceTrend.Change(7, -7 * GB), SpaceTrend.Compare(Series(20, i => 100 - i)));
        Assert.Equal(new SpaceTrend.Change(2, 2 * GB), SpaceTrend.Compare(Series(3, i => 100 + i)));
        Assert.True(SpaceTrend.Compare(Series(8, _ => 100))!.IsStable);
    }

    [Fact]
    public void Particao_redimensionada_nao_conta_como_consumo()
    {
        var s = Series(10, _ => 300, 500);
        s.Add(new SpaceSample(Today.AddDays(1), 100 * GB, 300 * GB));
        Assert.Null(SpaceTrend.Compare(s));
    }

    // ---------------------------------------------------------------- previsão

    [Fact]
    public void Queda_constante_gera_previsao()
    {
        // 2 GB por dia, 40 GB livres hoje
        Assert.Equal(20, SpaceTrend.DaysUntilFull(Series(21, i => 80 - 2 * i)));
        Assert.Equal(20, SpaceTrend.DaysUntilFull(Series(21, i => 80 - 2 * i).Where((_, i) => i % 2 == 0).ToList()));
    }

    public static TheoryData<string, List<SpaceSample>> NotFirm => new()
    {
        { "poucos dias", Series(9, i => 80 - 2 * i) },
        { "período curto", Series(13, i => 80 - 2 * i) },
        { "subindo", Series(30, i => 40 + 2 * i) },
        { "parado", Series(30, _ => 40) },
        { "um salto só", Series(30, i => i < 15 ? 200 : 100) },
        { "dois saltos", Series(30, i => i < 8 ? 200 : i < 22 ? 150 : 100) },
        { "caiu e parou", Series(30, i => i < 14 ? 100 - 5 * i : 30) },
        { "vai e volta", Series(30, i => 100 + 30 * Math.Sin(i / 2.0) - i) },
        { "queda desprezível", Series(30, i => 40 - 0.05 * i) },
        { "longe demais", Series(30, i => 450 - i) },
        { "vazio", [] },
    };

    [Theory]
    [MemberData(nameof(NotFirm))]
    public void Sem_tendencia_firme_nao_ha_previsao(string why, List<SpaceSample> samples) =>
        Assert.True(SpaceTrend.DaysUntilFull(samples) is null, why);

    // ---------------------------------------------------------------- tela

    [Theory]
    [InlineData(500, 40, true)]    // 8% livre
    [InlineData(64, 9, true)]      // 14% livre e menos de 10 GB
    [InlineData(2000, 890, false)]
    [InlineData(1, 1, false)]      // partição pequena e vazia não é falta de espaço
    public void Pouco_espaco(long total, long free, bool low) =>
        Assert.Equal(low, new DriveRow { Total = total * GB, Free = free * GB }.IsLow);

    [Fact]
    public void Grafico_nao_exagera_oscilacao_pequena()
    {
        var y = SparklineControl.Normalize(Series(5, i => 100 + i * 0.1)).Select(p => p.Y).ToList();
        Assert.True(y.Max() - y.Min() < 0.1);
        var x = SparklineControl.Normalize([new(Today.AddDays(-10), GB, 9 * GB), new(Today.AddDays(-1), GB, 9 * GB), new(Today, GB, 9 * GB)]);
        Assert.Equal(0.9, x[1].X, 3); // dias sem amostra ocupam o lugar deles
    }

    [Fact]
    public void Grafico_desenha_com_e_sem_dia_selecionado()
    {
        Exception? error = null;
        var thread = new Thread(() =>
        {
            try
            {
                foreach (var hover in new[] { -1, 0, 8, 99 })
                {
                    var c = new SparklineControl { Samples = Series(20, i => 100 - i + 3 * Math.Sin(i)), Stroke = Brushes.MediumPurple, Surface = Brushes.White, Axis = Brushes.LightGray, Text = Brushes.Gray };
                    c.Measure(new Size(360, 76));
                    c.Arrange(new Rect(0, 0, 360, 76));
                    c.SetHover(hover);
                    c.UpdateLayout();
                    var bmp = new RenderTargetBitmap(360, 76, 96, 96, PixelFormats.Pbgra32);
                    bmp.Render(c);
                    if (Environment.GetEnvironmentVariable("SPARK_OUT") is { Length: > 0 } dir)
                    {
                        var enc = new PngBitmapEncoder { Frames = { BitmapFrame.Create(bmp) } };
                        using var fs = File.Create(Path.Combine(dir, "spark" + hover + ".png"));
                        enc.Save(fs);
                    }
                    var px = new byte[360 * 76 * 4];
                    bmp.CopyPixels(px, 360 * 4, 0);
                    Assert.Contains(px, b => b != 0);
                }
            }
            catch (Exception ex) { error = ex; }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        thread.Join();
        Assert.Null(error);
    }
}

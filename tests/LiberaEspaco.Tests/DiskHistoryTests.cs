using LiberaEspaco.Services;
using Xunit;

namespace LiberaEspaco.Tests;

public class DiskHistoryTests
{
    private static readonly DateOnly Today = new(2026, 6, 30);

    private static DiskHealth Disk(int? used = 3, long? errors = 0, DiskState state = DiskState.Healthy, int number = 0, long? hours = 6000, long? moved = null, DiskKind kind = DiskKind.Nvme)
        => new() { Number = number, Model = "SSD X", Size = 1000, Kind = kind, LifeUsed = used, MediaErrors = errors, State = state, Reasons = ["motivo"], PowerOnHours = hours, Reallocated = moved, BytesWritten = 5 };

    [Fact]
    public void Uma_leitura_por_dia_sem_perder_o_que_ja_havia()
    {
        using var tmp = new TestSetup.TempFolder();
        var file = Path.Combine(tmp.Path, "h.json");
        var d = Disk();
        DiskHistoryService.Record([d], Today.AddDays(-40), file);
        DiskHistoryService.Record([Disk(5)], Today, file);
        DiskHistoryService.Record([Disk(null)], Today, file); // sem administrador falta a vida útil
        var s = DiskHistoryService.SamplesOf(d, [d], Today, file);
        Assert.Equal([97, 95], s.Select(x => x.LifeLeft!.Value));
        Assert.DoesNotContain(DiskHistoryService.SamplesOf(d, [d], Today.AddDays(-1), file), x => x.Date == Today);

        File.WriteAllText(file, "{quebrado");
        DiskHistoryService.Record([d], Today, file);
        Assert.Single(DiskHistoryService.SamplesOf(d, [d], Today, file));
    }

    [Fact]
    public void Discos_iguais_nao_se_misturam()
    {
        using var tmp = new TestSetup.TempFolder();
        var file = Path.Combine(tmp.Path, "h.json");
        DiskHealth[] two = [Disk(10), Disk(50, number: 1)];
        DiskHistoryService.Record(two, Today, file);
        Assert.Equal(50, Assert.Single(DiskHistoryService.SamplesOf(two[1], two, Today, file)).LifeLeft);
    }

    [Fact]
    public void Ritmo_so_depois_de_um_mes()
    {
        static DiskSample S(int daysAgo, int life, long written = 0) => new(Today.AddDays(-daysAgo), life, written, null, null, null);
        Assert.Contains("Acompanhando desde", DiskHistoryService.TrendText(Disk(3), [S(10, 98)], Today));
        Assert.Contains("não caiu nos últimos 60 dias", DiskHistoryService.TrendText(Disk(3), [S(60, 97)], Today));
        // 3% usados em 6000 horas: 1% a cada 2000 h; 97% × 2000 h = 22 anos
        Assert.Contains("mais de 20 anos", DiskHistoryService.TrendText(Disk(3), [], Today));
        // 6% em 152 dias = 1,2% por mês; 84% / 1,2 = 70 meses
        var falling = DiskHistoryService.TrendText(Disk(16), [S(152, 90), S(1, 84)], Today);
        Assert.Contains("Caiu 6% em 152 dias", falling);
        Assert.Contains("cerca de 6 anos", falling);
        Assert.Equal("", DiskHistoryService.TrendText(Disk(null), [], Today));
        Assert.Equal("", DiskHistoryService.WrittenText([S(3, 90, 1), S(0, 90, 9)]));
        Assert.NotEqual("", DiskHistoryService.WrittenText([S(30, 90, 0), S(0, 90, 1L << 40)]));
    }

    [Fact]
    public void Avisa_uma_vez_so_quando_piora()
    {
        using var tmp = new TestSetup.TempFolder();
        var file = Path.Combine(tmp.Path, "h.json");
        Assert.Empty(DiskHistoryService.TakeNews([Disk()], file));
        Assert.Empty(DiskHistoryService.TakeNews([Disk()], file));
        Assert.Contains("0 para 2", Assert.Single(DiskHistoryService.TakeNews([Disk(errors: 2)], file)).Reason);
        Assert.Empty(DiskHistoryService.TakeNews([Disk(errors: 2)], file));
        Assert.Equal("motivo", Assert.Single(DiskHistoryService.TakeNews([Disk(errors: 2, state: DiskState.Attention)], file)).Reason);
        Assert.Empty(DiskHistoryService.TakeNews([Disk(errors: null, state: DiskState.NotReported)], file)); // leitura incompleta não esquece
        Assert.Empty(DiskHistoryService.TakeNews([Disk(errors: 2, state: DiskState.Attention)], file));
        Assert.Single(DiskHistoryService.TakeNews([Disk(errors: 2, state: DiskState.Critical)], file));
        Assert.Single(DiskHistoryService.TakeNews([Disk(used: 81, errors: 2, state: DiskState.Critical)], file)); // passou dos 20%
    }

    [Fact]
    public void Problema_ja_visto_ou_so_calor_nao_avisa()
    {
        using var tmp = new TestSetup.TempFolder();
        var file = Path.Combine(tmp.Path, "h.json");
        DiskHistoryService.MarkSeen([Disk(state: DiskState.Attention)], file);
        Assert.Empty(DiskHistoryService.TakeNews([Disk(state: DiskState.Attention)], file));

        var hot = new DiskHealth { Model = "Quente", Kind = DiskKind.Nvme, Nvme = null, TemperatureInfo = new TemperatureInfo(90, 80, 85) };
        DiskHealthRules.Apply(hot);
        Assert.Equal((DiskState.Attention, true), (hot.State, hot.OnlyHot));
        Assert.Empty(DiskHistoryService.TakeNews([hot], file));
        // disco nunca visto que já chega com problema é notícia
        Assert.Single(DiskHistoryService.TakeNews([new DiskHealth { Model = "Outro", Kind = DiskKind.HardDisk, State = DiskState.Critical, Reasons = ["x"] }], file));
    }
}

using LiberaEspaco.Services;
using Xunit;

namespace LiberaEspaco.Tests;

public class DiskBenchmarkTests
{
    private static DiskBenchmarkDrive Drive(DriveType type = DriveType.Fixed, bool ready = true, bool readOnly = false, long free = 100L << 30, uint serial = 7, string root = "D:\\")
        => new(root, "Dados", type, ready, readOnly, free, serial);

    private static DiskBenchmarkResult Result(double seqRead, double randomIops)
        => new() { Root = "D:\\", VolumeSerial = 7, SequentialRead = new(seqRead, seqRead), RandomRead = new(randomIops * 4096 / 1e6, randomIops) };

    [Fact]
    public void Calcula_MBps_decimal_e_IOPS()
    {
        var m = DiskMeasure.From(4096 * 10_000, TimeSpan.FromSeconds(2), 4096)!;
        Assert.Equal(20.48, m.MBps, 6);
        Assert.Equal(5000, m.Iops, 6);
    }

    [Fact]
    public void Sem_bytes_ou_sem_tempo_nao_inventa_numero()
    {
        Assert.Null(DiskMeasure.From(0, TimeSpan.FromSeconds(1), 4096));
        Assert.Null(DiskMeasure.From(4096, TimeSpan.Zero, 4096));
        Assert.Equal("não informado", DiskBenchmarkService.SpeedText(null));
    }

    [Theory]
    [InlineData("d", "D:\\")]
    [InlineData("D:", "D:\\")]
    [InlineData(" c:\\ ", "C:\\")]
    [InlineData("", null)]
    [InlineData("1", null)]
    [InlineData("D\\", null)]
    [InlineData("C:\\Windows", null)]
    [InlineData("\\\\x", null)]
    [InlineData(null, null)]
    public void Normaliza_a_letra(string? text, string? expected) => Assert.Equal(expected, DiskBenchmarkService.NormalizeRoot(text));

    [Fact]
    public void Bloqueia_unidades_que_nao_dao_para_testar()
    {
        Assert.Null(DiskBenchmarkService.Blocker(Drive(), 512));
        Assert.Null(DiskBenchmarkService.Blocker(Drive(DriveType.Removable), 512));
        Assert.Contains("rede", DiskBenchmarkService.Blocker(Drive(DriveType.Network, ready: false), 512));
        Assert.NotNull(DiskBenchmarkService.Blocker(Drive(DriveType.CDRom), 512));
        Assert.NotNull(DiskBenchmarkService.Blocker(Drive(ready: false), 512));
        Assert.Contains("somente leitura", DiskBenchmarkService.Blocker(Drive(readOnly: true), 512));
    }

    [Fact]
    public void Exige_espaco_do_arquivo_mais_a_folga()
    {
        var need = (512L << 20) + DiskBenchmarkService.FreeMargin;
        Assert.Null(DiskBenchmarkService.Blocker(Drive(free: need), 512));
        Assert.NotNull(DiskBenchmarkService.Blocker(Drive(free: need - 1), 512));
    }

    [Theory]
    [InlineData(150, 120, "HD ou pendrive")]
    [InlineData(600, 200, "lento para muitos arquivos pequenos")]
    [InlineData(40, 1500, "USB 2.0")]
    [InlineData(550, 9000, "SSD SATA. Bom")]
    [InlineData(1800, 12000, "NVMe de entrada")]
    [InlineData(7000, 18000, "típico de SSD NVMe")]
    public void Interpreta_por_faixa(double seqRead, double iops, string expected)
        => Assert.Contains(expected, DiskBenchmarkService.Interpret(Result(seqRead, iops)));

    [Fact]
    public void Resultado_incompleto_nao_e_interpretado() => Assert.Equal("", DiskBenchmarkService.Interpret(new DiskBenchmarkResult()));

    [Fact]
    public void Progresso_sobe_de_0_a_100_e_o_teste_cabe_em_30_segundos()
    {
        var stages = Enum.GetValues<DiskBenchmarkStage>();
        Assert.Equal(0, DiskBenchmarkService.Overall(stages[0], 0));
        Assert.Equal(100, DiskBenchmarkService.Overall(stages[^1], 1), 6);
        foreach (var (a, b) in stages.Zip(stages.Skip(1)))
            Assert.Equal(DiskBenchmarkService.Overall(a, 1), DiskBenchmarkService.Overall(b, 0), 6);
        Assert.True(stages.Sum(s => DiskBenchmarkService.Limit(s).TotalSeconds) <= 28);
    }

    [Fact]
    public void Guarda_so_o_ultimo_resultado_de_cada_unidade()
    {
        using var temp = new TestSetup.TempFolder();
        var path = Path.Combine(temp.Path, "disk-benchmark.json");
        DiskBenchmarkStore.Save(Result(100, 100), path);
        DiskBenchmarkStore.Save(Result(200, 100) with { VolumeSerial = 8, Root = "E:\\" }, path);
        DiskBenchmarkStore.Save(Result(300, 100), path);
        var all = DiskBenchmarkStore.Load(path);
        Assert.Equal(2, all.Count);
        Assert.Equal(300, DiskBenchmarkStore.Find(all, Drive())!.SequentialRead!.MBps);
        Assert.Null(DiskBenchmarkStore.Find(all, Drive())!.RandomWrite);
        // mesma letra, outro volume: não mostra o resultado do disco antigo
        Assert.Null(DiskBenchmarkStore.Find(all, Drive(serial: 99)));
    }

    [Fact]
    public void Historico_corrompido_vira_lista_vazia()
    {
        using var temp = new TestSetup.TempFolder();
        Assert.Empty(DiskBenchmarkStore.Load(temp.Write("disk-benchmark.json", "{ quebrado")));
        Assert.Empty(DiskBenchmarkStore.Load(Path.Combine(temp.Path, "nao-existe.json")));
    }

    [Fact]
    public void Limpeza_apaga_so_o_arquivo_do_teste()
    {
        using var temp = new TestSetup.TempFolder();
        var folder = Path.Combine(temp.Path, DiskBenchmarkService.FolderName);
        var own = temp.Write(DiskBenchmarkService.FolderName + "\\" + DiskBenchmarkService.FileName, "x");
        var other = temp.Write(DiskBenchmarkService.FolderName + "\\foto.jpg", "x");
        Assert.True(DiskBenchmarkService.CleanLeftovers(temp.Path));
        Assert.False(File.Exists(own));
        Assert.True(File.Exists(other));
        File.Delete(other);
        Assert.True(DiskBenchmarkService.CleanLeftovers(temp.Path));
        Assert.False(Directory.Exists(folder));
        Assert.True(DiskBenchmarkService.CleanLeftovers(temp.Path));
    }

    [Fact]
    public void Limpeza_nao_toca_em_arquivo_em_uso()
    {
        using var temp = new TestSetup.TempFolder();
        var own = temp.Write(DiskBenchmarkService.FolderName + "\\" + DiskBenchmarkService.FileName, "x");
        using (new FileStream(own, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
            Assert.False(DiskBenchmarkService.CleanLeftovers(temp.Path));
        Assert.True(File.Exists(own));
    }

    [Fact]
    public void Erros_conhecidos_tem_mensagem_propria()
    {
        Assert.Contains("administrador", DiskBenchmarkService.ErrorText(5, "x"));
        Assert.Contains("espaço", DiskBenchmarkService.ErrorText(112, "x"));
        Assert.Contains("detalhe", DiskBenchmarkService.ErrorText(9999, "detalhe"));
    }

    [Fact]
    public void Arquivo_sem_cache_grava_le_e_some_ao_fechar()
    {
        // arquivo minúsculo (1 MB), só para exercitar a fila; não mede nada
        using var temp = new TestSetup.TempFolder();
        var path = Path.Combine(temp.Path, "fila.tmp");
        using (var file = LiberaEspaco.Native.OverlappedFile.Create(path, 1 << 20))
        {
            Assert.True(File.Exists(path));
            foreach (var write in new[] { true, false })
            {
                var seen = new List<long>();
                var (bytes, elapsed) = file.Run(write, 65536, 4, 1 << 20, TimeSpan.FromSeconds(20), i => { seen.Add(i); return i * 65536; }, null, CancellationToken.None);
                Assert.Equal(1 << 20, bytes);
                Assert.True(elapsed > TimeSpan.Zero);
                Assert.Equal(16, seen.Count);
            }
            Assert.ThrowsAny<OperationCanceledException>(() => file.Run(false, 4096, 1, 1 << 20, TimeSpan.FromSeconds(5), _ => 0, null, new CancellationToken(true)));
            // cancelamento no meio do teste, com operações na fila
            using var cts = new CancellationTokenSource();
            Assert.ThrowsAny<OperationCanceledException>(() => file.Run(false, 4096, 4, long.MaxValue, TimeSpan.FromSeconds(20),
                i => { if (i == 50) cts.Cancel(); return 0; }, null, cts.Token));
        }
        Assert.False(File.Exists(path));
    }

    [Fact]
    public void Criar_nunca_sobrescreve_arquivo_existente()
    {
        using var temp = new TestSetup.TempFolder();
        var path = temp.Write("ja-existe.tmp", "importante");
        Assert.ThrowsAny<System.ComponentModel.Win32Exception>(() => LiberaEspaco.Native.OverlappedFile.Create(path, 4096));
        Assert.Equal("importante", File.ReadAllText(path));
    }
}

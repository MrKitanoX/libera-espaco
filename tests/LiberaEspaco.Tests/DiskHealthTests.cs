using System.Buffers.Binary;
using System.Text;
using LiberaEspaco.Services;
using Xunit;

namespace LiberaEspaco.Tests;

public class DiskHealthTests
{
    // ---------------------------------------------------------------- blocos de exemplo

    private static byte[] Nvme(byte warning = 0, int kelvin = 317, byte spare = 100, byte threshold = 10, byte used = 3, ulong written = 1, ulong media = 0)
    {
        var b = new byte[512];
        b[0] = warning;
        BinaryPrimitives.WriteUInt16LittleEndian(b.AsSpan(1), (ushort)kelvin);
        b[3] = spare; b[4] = threshold; b[5] = used;
        void Put(int o, ulong v) => BinaryPrimitives.WriteUInt64LittleEndian(b.AsSpan(o), v);
        Put(32, 2); Put(48, written); Put(112, 612); Put(128, 1398); Put(144, 11); Put(160, media);
        return b;
    }

    private static byte[] Wrap(byte[] log)
    {
        var b = new byte[48 + log.Length];
        void Put(int o, int v) => BinaryPrimitives.WriteInt32LittleEndian(b.AsSpan(o), v);
        Put(0, 48); Put(4, 48); Put(8, 3); Put(12, 2); Put(16, 2); Put(24, 40); Put(28, 512);
        log.CopyTo(b, 48);
        return b;
    }

    private static byte[] Seal(byte[] b)
    {
        byte sum = 0;
        foreach (var x in b.AsSpan(0, 511)) sum += x;
        b[511] = (byte)-sum;
        return b;
    }

    private static byte[] Smart(params (byte Id, byte Flags, byte Current, ulong Raw)[] list)
    {
        var b = new byte[512];
        for (var i = 0; i < list.Length; i++)
        {
            var o = 2 + i * 12;
            b[o] = list[i].Id; b[o + 1] = list[i].Flags; b[o + 3] = b[o + 4] = list[i].Current;
            for (var j = 0; j < 6; j++) b[o + 5 + j] = (byte)(list[i].Raw >> 8 * j);
        }
        return Seal(b);
    }

    private static byte[] Thresholds(params (byte Id, byte Limit)[] list)
    {
        var b = new byte[512];
        for (var i = 0; i < list.Length; i++) (b[2 + i * 12], b[3 + i * 12]) = list[i];
        return Seal(b);
    }

    private static DiskHealth Ata(DiskKind kind, string model, byte[] smart, byte[]? thresholds = null)
    {
        var d = new DiskHealth { Kind = kind, Model = model, Smart = DiskParsing.ParseSmart(smart, thresholds) };
        DiskHealthRules.Apply(d);
        return d;
    }

    private static DiskHealth NvmeDisk(byte[] log)
    {
        var d = new DiskHealth { Kind = DiskKind.Nvme, Model = "X", Nvme = DiskParsing.ParseNvmeHealth(log) };
        DiskHealthRules.Apply(d);
        return d;
    }

    // ---------------------------------------------------------------- NVMe

    [Fact]
    public void Nvme_le_deslocamentos_e_unidades()
    {
        var n = DiskParsing.ParseNvmeDescriptor(Wrap(Nvme(written: 11_483_981)))!;
        Assert.Equal(44, n.TemperatureC);
        Assert.Equal(3, n.PercentageUsed);
        Assert.Equal(1_024_000, n.BytesRead);
        Assert.Equal(11_483_981L * 512_000, n.BytesWritten);
        Assert.Equal((612, 1398, 11, 0), (n.PowerCycles, n.PowerOnHours, n.UnsafeShutdowns, n.MediaErrors));
    }

    [Fact]
    public void Nvme_contador_de_128_bits_satura()
    {
        var log = Nvme();
        log[48 + 15] = 1;
        Assert.Equal(long.MaxValue, DiskParsing.ParseNvmeHealth(log)!.BytesWritten);
    }

    [Fact]
    public void Nvme_recusa_resposta_invalida()
    {
        Assert.Null(DiskParsing.ParseNvmeDescriptor(null));
        Assert.Null(DiskParsing.ParseNvmeDescriptor(new byte[560]));
        Assert.Null(DiskParsing.ParseNvmeDescriptor(Wrap(new byte[512])));
        var b = Wrap(Nvme());
        BinaryPrimitives.WriteUInt32LittleEndian(b.AsSpan(24), 0xFFFFFFF0);
        Assert.Null(DiskParsing.ParseNvmeDescriptor(b));
        Assert.Null(DiskParsing.ParseNvmeHealth(Nvme(kelvin: 0))!.TemperatureC);
    }

    [Theory]
    [InlineData(0, 100, 3, 0, DiskState.Healthy)]
    [InlineData(0, 100, 89, 0, DiskState.Healthy)]
    [InlineData(0, 100, 90, 0, DiskState.Attention)]
    [InlineData(0, 100, 255, 0, DiskState.Attention)]
    [InlineData(0, 100, 3, 2, DiskState.Attention)]
    [InlineData(0, 10, 3, 0, DiskState.Healthy)]
    [InlineData(0, 9, 3, 0, DiskState.Critical)]
    [InlineData(1, 100, 3, 0, DiskState.Critical)]
    [InlineData(2, 100, 3, 0, DiskState.Attention)]
    [InlineData(4, 100, 3, 0, DiskState.Critical)]
    [InlineData(8, 100, 3, 0, DiskState.Critical)]
    [InlineData(16, 100, 3, 0, DiskState.Attention)]
    public void Nvme_estado(byte warning, byte spare, byte used, int media, DiskState expected)
    {
        var d = NvmeDisk(Nvme(warning, spare: spare, used: used, media: (ulong)media));
        Assert.Equal(expected, d.State);
        Assert.NotEmpty(d.Reasons);
        Assert.InRange(d.LifeLeft!.Value, 0, 100);
    }

    [Fact]
    public void Temperatura_usa_o_limite_do_disco()
    {
        var d = new DiskHealth { Kind = DiskKind.Nvme, Nvme = DiskParsing.ParseNvmeHealth(Nvme(kelvin: 273 + 82)), TemperatureInfo = new(82, 84, 88) };
        DiskHealthRules.Apply(d);
        Assert.Equal(DiskState.Healthy, d.State);
        Assert.Equal(DiskState.Attention, NvmeDisk(Nvme(kelvin: 273 + 82)).State);
    }

    // ---------------------------------------------------------------- estruturas do Windows

    [Fact]
    public void Descritor_junta_fabricante_e_modelo()
    {
        var b = new byte[200];
        BinaryPrimitives.WriteInt32LittleEndian(b.AsSpan(12), 60);
        BinaryPrimitives.WriteInt32LittleEndian(b.AsSpan(16), 80);
        BinaryPrimitives.WriteInt32LittleEndian(b.AsSpan(20), 120);
        b[28] = 0x07; b[10] = 1;
        Encoding.ASCII.GetBytes("SanDisk ").CopyTo(b, 60);
        Encoding.ASCII.GetBytes("Ultra   Fit  ").CopyTo(b, 80);
        Encoding.ASCII.GetBytes("1.00").CopyTo(b, 120);
        Assert.Equal(new DeviceDescriptor("SanDisk Ultra Fit", "1.00", 7, true), DiskParsing.ParseDescriptor(b));
        Assert.Null(DiskParsing.ParseDescriptor(new byte[8]));
    }

    [Fact]
    public void Temperatura_do_windows_ignora_sensor_nao_informado()
    {
        var b = new byte[56];
        void Put(int o, short v) => BinaryPrimitives.WriteInt16LittleEndian(b.AsSpan(o), v);
        Put(8, 88); Put(10, 84); Put(12, 2); Put(26, short.MinValue); Put(42, 44);
        Assert.Equal(new TemperatureInfo(44, 84, 88), DiskParsing.ParseTemperature(b));
        Put(12, 1); Put(10, 0);
        Assert.Equal(new TemperatureInfo(null, null, 88), DiskParsing.ParseTemperature(b));
    }

    [Fact]
    public void Extensoes_do_volume_dao_os_discos()
    {
        var b = new byte[56];
        b[0] = 2; b[8] = 1; b[32] = 3;
        Assert.Equal([1, 3], DiskParsing.ParseExtents(b));
        b[0] = 9;
        Assert.Equal([1, 3], DiskParsing.ParseExtents(b));
    }

    [Theory]
    [InlineData(0x11, null, DiskKind.Nvme)]
    [InlineData(0x0B, false, DiskKind.SataSsd)]
    [InlineData(0x0B, true, DiskKind.HardDisk)]
    [InlineData(0x0B, null, DiskKind.Unknown)]
    [InlineData(0x07, true, DiskKind.Usb)]
    [InlineData(0x0F, false, DiskKind.Virtual)]
    public void Tipo_do_disco(int bus, bool? seek, DiskKind expected) => Assert.Equal(expected, DiskHealthRules.KindOf(bus, seek));

    // ---------------------------------------------------------------- SMART ATA

    [Fact]
    public void Smart_le_atributos_e_limites()
    {
        var a = Assert.Single(DiskParsing.ParseSmart(Smart((5, 3, 98, 0x0605_0403_0201)), Thresholds((5, 36))));
        Assert.Equal(new SmartAttribute(5, true, 98, 98, 0x0605_0403_0201, 36), a);
        var bad = Smart((5, 3, 98, 1));
        bad[20]++;
        Assert.Empty(DiskParsing.ParseSmart(bad, null));
    }

    [Theory]
    [InlineData(5, 9, DiskState.Healthy)]
    [InlineData(5, 10, DiskState.Attention)]
    [InlineData(197, 1, DiskState.Attention)]
    [InlineData(198, 1, DiskState.Attention)]
    [InlineData(1, 123_456_789, DiskState.Healthy)]     // Seagate: valor cru alto é normal
    public void Hd_estado_pelos_setores(byte id, long raw, DiskState expected)
        => Assert.Equal(expected, Ata(DiskKind.HardDisk, "ST2000DM008", Smart((id, 3, 100, (ulong)raw))).State);

    [Fact]
    public void Ssd_sata_nao_alarma_por_contador_de_setor()
        => Assert.Equal(DiskState.Healthy, Ata(DiskKind.SataSsd, "Qualquer SSD", Smart((5, 3, 100, 500), (197, 2, 100, 7))).State);

    [Theory]
    [InlineData(3, 36, 36, DiskState.Critical)]
    [InlineData(3, 37, 36, DiskState.Healthy)]
    [InlineData(2, 30, 36, DiskState.Healthy)]      // atributo de idade, não de falha
    [InlineData(3, 1, 0, DiskState.Healthy)]        // sem limite
    public void Limite_do_fabricante(byte flags, byte current, byte limit, DiskState expected)
        => Assert.Equal(expected, Ata(DiskKind.HardDisk, "WDC", Smart((3, flags, current, 0)), Thresholds((3, limit))).State);

    [Fact]
    public void Ssd_samsung_informa_vida_e_total_gravado()
    {
        var d = Ata(DiskKind.SataSsd, "Samsung SSD 860 EVO 1TB", Smart((9, 2, 95, 24_397), (177, 3, 93, 120), (190, 2, 60, 0x2D00_0000_0028), (241, 2, 99, 2_000_000)));
        Assert.Equal(93, d.LifeLeft);
        Assert.Equal(1_024_000_000, d.BytesWritten);
        Assert.Equal(40, d.Temperature);
        Assert.Equal(24_397, d.PowerOnHours);
        Assert.Null(d.Pending);
    }

    private static readonly (byte, byte, byte, ulong)[] SiliconMotion =
        [(9, 2, 100, 24_397), (160, 2, 100, 0), (161, 2, 100, 100), (163, 2, 100, 18), (164, 2, 100, 342_852), (165, 2, 100, 352), (166, 2, 100, 57),
         (167, 2, 100, 302), (168, 2, 100, 5_050), (169, 2, 100, 95), (177, 2, 100, 0), (241, 2, 100, 6_035_277), (242, 2, 100, 13_284_972)];

    [Fact]
    public void Silicon_Motion_e_reconhecido_pelo_conjunto_de_atributos()
    {
        var d = Ata(DiskKind.SataSsd, "XrayDisk 2TB SSD", Smart(SiliconMotion));
        Assert.Equal(95, d.LifeLeft);
        Assert.Equal(6_035_277L << 25, d.BytesWritten);
        Assert.Equal(13_284_972L << 25, d.BytesRead);
    }

    [Fact]
    public void Marca_desconhecida_nao_inventa_vida_nem_total_gravado()
    {
        // 169 não bate com 167/168: não é o mapa da Silicon Motion
        var other = SiliconMotion.Select(a => a.Item1 == 169 ? (a.Item1, a.Item2, a.Item3, 12UL) : a).ToArray();
        var d = Ata(DiskKind.SataSsd, "XrayDisk 2TB SSD", Smart(other));
        Assert.Null(d.LifeLeft);
        Assert.Null(d.BytesWritten);
        Assert.Equal(DiskState.Healthy, d.State);
    }

    [Fact]
    public void Estatisticas_ata_so_valem_quando_marcadas_como_validas()
    {
        var b = new byte[8 * 512];
        void Stat(int page, int offset, ulong value, bool valid = true)
        {
            b[page * 512] = 1; b[page * 512 + 2] = (byte)page;
            BinaryPrimitives.WriteUInt64LittleEndian(b.AsSpan(page * 512 + offset), value | (valid ? 3UL : 2UL) << 62);
        }
        Stat(1, 16, 24_000); Stat(1, 24, 1_000_000); Stat(1, 40, 5, valid: false); Stat(7, 8, 104);
        var s = DiskParsing.ParseStatistics(b)!;
        Assert.Equal(new AtaStatistics(104, 24_000, null, 1_000_000, null, null, null), s);
        Assert.Null(DiskParsing.ParseStatistics(new byte[8 * 512]));
        Assert.Null(DiskParsing.ParseStatistics(new byte[100]));

        var d = new DiskHealth { Kind = DiskKind.SataSsd, Model = "Genérico", Statistics = s };
        DiskHealthRules.Apply(d);
        Assert.Equal(0, d.LifeLeft);
        Assert.Equal(512_000_000, d.BytesWritten);
        Assert.Equal(DiskState.Attention, d.State);
    }

    // ---------------------------------------------------------------- Windows

    [Fact]
    public void Json_do_powershell()
    {
        var w = DiskParsing.ParseWindowsDisks("""
            [{"n":1,"model":" WD ","fw":"731150WD","health":0,"op":[2],"wear":null,"temp":44,"hours":12,"uncorrected":null},{"n":0,"health":2,"op":[2,5]}]
            aviso qualquer
            """);
        Assert.Equal(2, w.Count);
        Assert.Equal(("WD", 0, 44, 12), (w[0].Model, w[0].HealthStatus, w[0].Temperature, w[0].PowerOnHours));
        Assert.Null(w[0].Wear);
        Assert.Equal([2, 5], w[1].OperationalStatus);
        Assert.Empty(DiskParsing.ParseWindowsDisks("tempo esgotado"));
        Assert.Empty(DiskParsing.ParseWindowsDisks("[{quebrado]"));
        Assert.Empty(DiskParsing.ParseWindowsDisks("[]"));
    }

    [Theory]
    [InlineData(DiskKind.SataSsd, 0, DiskState.Healthy)]
    [InlineData(DiskKind.SataSsd, null, DiskState.NotReported)]
    [InlineData(DiskKind.Usb, 0, DiskState.NotReported)]
    [InlineData(DiskKind.Usb, 2, DiskState.Critical)]
    [InlineData(DiskKind.HardDisk, 1, DiskState.Attention)]
    public void Estado_so_com_dados_do_windows(DiskKind kind, int? health, DiskState expected)
    {
        var d = new DiskHealth { Kind = kind, Windows = new WindowsDiskInfo(0, "X", "", health, [], 0, null, 0, null) };
        DiskHealthRules.Apply(d);
        Assert.Equal(expected, d.State);
        Assert.Null(d.LifeLeft);
        Assert.Null(d.PowerOnHours);
    }

    [Fact]
    public void Falha_prevista_e_critica_e_o_relatorio_mostra_o_motivo()
    {
        var d = new DiskHealth { Kind = DiskKind.HardDisk, Model = "WDC", FailurePredicted = true };
        DiskHealthRules.Apply(d);
        Assert.Equal(DiskState.Critical, d.State);
        var report = DiskHealthService.BuildReport([d], true);
        Assert.Contains(d.Reasons[0], report);
        Assert.Contains("Não informado", report);
    }
}

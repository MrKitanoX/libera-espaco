using System.Text;
using LiberaEspaco.Services;
using Xunit;

namespace LiberaEspaco.Tests;

public class SystemInfoTests
{
    // ---- SMBIOS

    private static byte[] Device(ushort size, byte type, ushort speed, ushort configured, uint extended, params string[] strings)
    {
        var d = new byte[0x22];
        d[0] = 17; d[1] = (byte)d.Length;
        BitConverter.TryWriteBytes(d.AsSpan(0x0C), size);
        d[0x0E] = 9; d[0x10] = 1; d[0x11] = 2; d[0x12] = type;
        BitConverter.TryWriteBytes(d.AsSpan(0x15), speed);
        d[0x17] = 3; d[0x18] = 4; d[0x1A] = 5;
        BitConverter.TryWriteBytes(d.AsSpan(0x1C), extended);
        BitConverter.TryWriteBytes(d.AsSpan(0x20), configured);
        return [.. d, .. Encoding.Latin1.GetBytes(string.Join('\0', strings)), 0, 0];
    }

    private static byte[] Table(params byte[][] parts)
    {
        var body = parts.SelectMany(p => p).Concat(new byte[] { 127, 4, 0, 0, 0, 0 }).ToArray();
        return [0, 3, 5, 0, .. BitConverter.GetBytes(body.Length), .. body];
    }

    [Fact]
    public void Smbios_le_pentes_e_conta_slots_vazios_sem_guardar_o_serial()
    {
        var raw = Table(
            [0, 5, 0, 0, 0, 0, 0], // estrutura sem textos
            Device(16384, 0x22, 4800, 6000, 0, "DIMM 1", "P0 CHANNEL A", "Corsair", "SERIAL123", "CMK32GX5M2B6000C36  "),
            Device(0, 2, 0, 0, 0, "DIMM 2", "P0 CHANNEL A", "Unknown", "Unknown", "Unknown"),
            Device(0x7FFF, 0x22, 4800, 6000, 32768, "DIMM 1", "P0 CHANNEL B", "04CB", "SERIAL456", "Unknown"));
        var (mods, slots) = SmbiosMemory.Parse(raw);
        Assert.Equal(3, slots);
        Assert.Equal(2, mods.Count);
        Assert.Equal(new MemoryModule("DIMM 1 (P0 CHANNEL A)", 16L << 30, "DDR5", 4800, 6000, "Corsair", "CMK32GX5M2B6000C36", false), mods[0]);
        Assert.Equal(32L << 30, mods[1].Bytes);
        Assert.Equal("", mods[1].Manufacturer);
        Assert.Equal("", mods[1].PartNumber);
        Assert.DoesNotContain("SERIAL", string.Join(" ", mods));
    }

    [Fact]
    public void Smbios_truncada_ou_invalida_nao_quebra()
    {
        var raw = Table(Device(16384, 0x22, 4800, 6000, 0, "DIMM 1", "A", "B", "C", "D"));
        for (var n = 0; n < raw.Length; n++) SmbiosMemory.Parse(raw[..n]);
        Assert.Empty(SmbiosMemory.Parse([0, 3, 0, 0, 255, 255, 255, 255, 17, 0, 0, 0]).Modules);
    }

    [Theory]
    [InlineData(1600, "DDR4", 3200)]
    [InlineData(3200, "DDR4", 3200)]
    [InlineData(3000, "DDR5", 6000)]
    [InlineData(3600, "DDR5", 3600)]
    [InlineData(1600, "DDR3", 1600)]
    [InlineData(0, "DDR5", 0)]
    public void Velocidade_informada_como_clock_e_dobrada(int read, string type, int expected) => Assert.Equal(expected, SmbiosMemory.NormalizeSpeed(read, type));

    [Theory]
    [InlineData("CMK5X16G1B52Z40A2", 5200)]
    [InlineData("CMK32GX5M2B6000C36", 6000)]
    [InlineData("CMK16GX4M2B3200C16", 3200)]
    [InlineData("F5-6000J3038F16G", 6000)]
    [InlineData("KF426C16BB/8", 2666)]
    [InlineData("KF560C36BBEK2-32", 6000)]
    [InlineData("M471A1K43DB1-CWE", null)]
    [InlineData("", null)]
    public void Velocidade_nominal_sai_so_de_codigos_conhecidos(string pn, int? expected) => Assert.Equal(expected, SmbiosMemory.RatedSpeed(pn));

    // ---- avisos

    private static MemoryModule Module(int configured, string pn = "F5-6000J3038F16G") => new("A2", 16L << 30, "DDR5", 4800, configured, "G Skill", pn, false);

    private static SystemReport Report(bool portable, params MemoryModule[] mods) => new()
    {
        Board = new("ASUSTeK", "B650", "1", null, "", portable),
        Memory = new(mods.Sum(m => m.Bytes), mods, 4)
    };

    [Fact]
    public void Aviso_de_xmp_so_com_certeza()
    {
        Assert.Contains("6000", Assert.Single(Report(false, Module(4800), Module(4800)).Advices(TimeSpan.Zero)).Text);
        Assert.Empty(Report(false, Module(6000), Module(6000)).Advices(TimeSpan.Zero));
        Assert.Empty(Report(false, Module(4800, "HMCG78AGBUA081N"), Module(4800, "HMCG78AGBUA081N")).Advices(TimeSpan.Zero)); // nominal desconhecida
        Assert.Empty(Report(false, Module(4800), Module(4800, "HMCG78AGBUA081N")).Advices(TimeSpan.Zero));
        Assert.Empty(Report(false, Module(0), Module(0)).Advices(TimeSpan.Zero));
        Assert.Empty(Report(true, Module(4800), Module(4800)).Advices(TimeSpan.Zero)); // notebook não tem o que ajustar
        Assert.Empty(new SystemReport().Advices(TimeSpan.Zero));
    }

    [Fact]
    public void Aviso_de_pente_unico_monitor_e_tempo_ligado()
    {
        Assert.False(Assert.Single(Report(false, Module(6000)).Advices(TimeSpan.Zero)).IsWarn);
        var r = Report(false, Module(6000), Module(6000));
        Assert.Contains("240", Assert.Single((r with { Monitors = [new("X", 2560, 1440, 59.95, 240)] }).Advices(TimeSpan.Zero)).Text);
        Assert.Empty((r with { Monitors = [new("X", 2560, 1440, 143.9, 144)] }).Advices(TimeSpan.Zero));
        Assert.Single(r.Advices(TimeSpan.FromDays(20)));
    }

    // ---- textos

    [Fact]
    public void Dado_ausente_aparece_como_nao_informado()
    {
        var text = new SystemReport().ToText(TimeSpan.FromMinutes(5));
        Assert.Contains("Processador: não informado", text);
        Assert.Contains("Memória: não informado", text);
        Assert.Contains("TPM: não informado", text);
        Assert.DoesNotContain("0 ", text);
    }

    [Theory]
    [InlineData("AMD Ryzen 7 9800X3D 8-Core Processor           ", "AMD Ryzen 7 9800X3D")]
    [InlineData("Intel(R) Core(TM) i7-9700K CPU @ 3.60GHz", "Intel Core i7-9700K")]
    [InlineData("13th Gen Intel(R) Core(TM) i5-13400F", "13th Gen Intel Core i5-13400F")]
    public void Nome_do_processador_fica_limpo(string raw, string expected) => Assert.Equal(expected, SystemReport.CleanCpuName(raw));

    [Theory]
    [InlineData("32.0.16.2147", true, "621.47")]
    [InlineData("31.0.15.0799", true, "507.99")]
    [InlineData("32.0.12011.1036", false, "32.0.12011.1036")]
    [InlineData("estranha", true, "estranha")]
    public void Versao_do_driver_como_o_fabricante_mostra(string v, bool nvidia, string expected) => Assert.Equal(expected, SystemReport.FriendlyDriverVersion(v, nvidia));

    [Theory]
    [InlineData(17103323136, "16 GB")]
    [InlineData(25757220864, "24 GB")]
    [InlineData(536870912, "512 MB")]
    public void Vram_acima_de_4_GB(long bytes, string expected) => Assert.Equal(expected, SystemReport.VramText(bytes));

    [Theory]
    [InlineData("PCI\\VEN_8086&DEV_4680", "Intel(R) UHD Graphics 770", true)]
    [InlineData("PCI\\VEN_8086&DEV_64A0", "Intel(R) Arc(TM) 140V GPU (16GB)", true)]
    [InlineData("PCI\\VEN_8086&DEV_56A0", "Intel(R) Arc(TM) A770 Graphics", false)]
    [InlineData("PCI\\VEN_8086&DEV_E20B", "Intel(R) Arc(TM) B580 Graphics", false)]
    [InlineData("PCI\\VEN_10DE&DEV_2D04", "NVIDIA GeForce RTX 5060 Ti", false)]
    public void Video_integrado_da_Intel(string id, string name, bool expected) => Assert.Equal(expected, SystemReport.IsIntelIntegrated(id, name));

    [Fact]
    public void Windows_datas_e_textos_de_fabrica()
    {
        Assert.Equal("Windows 11 Pro", SystemReport.WindowsEdition("Windows 10 Pro", 26100, false));
        Assert.Equal("Windows 10 Pro", SystemReport.WindowsEdition("Windows 10 Pro", 19045, false));
        Assert.Equal(new DateTime(2026, 11, 28), SystemReport.ParseUsDate("11-28-2026"));
        Assert.Equal(new DateTime(2026, 9, 15), SystemReport.ParseUsDate("09/15/2026"));
        Assert.Null(SystemReport.ParseUsDate("lixo"));
        Assert.Equal("", SystemReport.Clean("To be filled by O.E.M."));
        Assert.Equal("ASUSTeK", SystemReport.CleanMaker("ASUSTeK COMPUTER INC."));
        Assert.Equal("Gigabyte", SystemReport.CleanMaker("Gigabyte Technology Co., Ltd."));
    }

    // ---- uso

    [Fact]
    public void Cpu_desconta_o_tempo_ocioso()
    {
        Assert.Equal(25, SystemUsage.CpuPercent((100, 1000), (175, 1100)));
        Assert.Null(SystemUsage.CpuPercent((100, 1000), (100, 1000)));
    }

    [Fact]
    public void Programas_somam_por_nome_e_ignoram_partes_do_Windows()
    {
        var top = SystemUsage.Group([(0, "", 9), (4, "System", 9999), (50, "Memory Compression", 9999), (10, "chrome.exe", 100), (11, "Chrome.exe", 300), (12, "a.exe", 350), (13, "b.exe", 1)], 2);
        Assert.Equal([new ProgramUsage("chrome.exe", 2, 400, 11), new ProgramUsage("a.exe", 1, 350, 12)], top);
    }

    [Fact]
    public void Nucleos_e_threads_pela_mascara()
    {
        static byte[] Core(ulong mask)
        {
            var b = new byte[48];
            b[4] = 48; b[30] = 1;
            BitConverter.TryWriteBytes(b.AsSpan(32), mask);
            return b;
        }
        Assert.Equal((3, 5), SystemInfoService.CountCores((byte[])[.. Core(0b11), .. Core(0b1100), .. Core(0b10000)]));
        Assert.Equal((0, 0), SystemInfoService.CountCores([1, 2, 3]));
    }
}

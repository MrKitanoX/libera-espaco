using LiberaEspaco.Services;
using Xunit;

namespace LiberaEspaco.Tests;

public class HardwareUsageTests
{
    [Fact]
    public void GPU_soma_programas_por_motor_e_mostra_o_mais_ocupado()
    {
        const string card = "luid_0x00000000_0x0000D3F1_phys_0";
        var gpu = HardwareUsage.Gpu(
            [("pid_1_" + card + "_eng_0_engtype_3D", 30), ("pid_22_" + card + "_eng_0_engtype_3D", 25), ("pid_1_" + card + "_eng_5_engtype_VideoDecode", 40), ("pid_1_luid_0x00000000_0x0000FFFF_phys_0_eng_0_engtype_3D", 50)],
            [(card, 2e9), ("luid_0x00000000_0x0000FFFF_phys_0", 5e6)]);
        Assert.Equal(55, gpu!.Percent);
        Assert.Equal(2_000_000_000, gpu.MemoryUsed);
        Assert.Null(HardwareUsage.Gpu([], []));
        Assert.Equal(100, HardwareUsage.Gpu([("pid_1_" + card + "_eng_0_engtype_3D", 130)], [])!.Percent);
    }

    [Fact]
    public void Disco_mostra_o_mais_ocupado_sem_contar_o_total()
    {
        var d = HardwareUsage.Disk([("0 C:", 90), ("1 D: E:", 35), ("_Total", 10)], 100, 50);
        Assert.Equal(65, d!.Percent);
        Assert.Equal("D: E:", d.Busiest);
        Assert.Equal(0, HardwareUsage.Disk([("0", 101)], 0, 0)!.Percent);
        Assert.Null(HardwareUsage.Disk([("_Total", 10)], 0, 0));
    }

    [Fact]
    public void Rede_usa_o_sentido_mais_ocupado()
    {
        var n = HardwareUsage.Network(25_000_000, 1_250_000, 2, 1000);
        Assert.Equal((100, 5, 10), (n!.DownMbps, n.UpMbps, n.Percent!.Value));
        Assert.Null(HardwareUsage.Network(1, 1, 1, null)!.Percent);
        Assert.Null(HardwareUsage.Network(-5, 1, 1, 1000));
        Assert.Null(HardwareUsage.Network(1, 1, 0, 1000));
    }
}

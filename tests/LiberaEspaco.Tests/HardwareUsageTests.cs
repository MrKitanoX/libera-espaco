using LiberaEspaco.Services;
using LiberaEspaco.Views.Controls;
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
    public void Programas_por_CPU_disco_e_video()
    {
        ProcessSample[] now = [new(10, "jogo.exe", 500, 60_000_000, 9000, 1), new(11, "jogo.exe", 500, 10_000_000, 0, 1), new(12, "novo.exe", 1, 99_000_000, 99999, 7)];
        var before = new Dictionary<int, ProcessSample> { [10] = new(10, "jogo.exe", 1, 20_000_000, 1000, 1), [11] = new(11, "jogo.exe", 1, 10_000_000, 0, 1), [12] = new(12, "antigo.exe", 1, 0, 0, 3) };
        var gpu = new Dictionary<int, double> { [12] = 40, [99] = 80 };

        // 4 s de processador em 2 s de relógio, num PC de 8 threads; o PID reaproveitado não conta
        Assert.Equal([new ProgramUsage("jogo.exe", 1, 25, 10)], ProgramMonitor.Rank(UsageKind.Cpu, now, before, 2, 8, gpu, 5));
        Assert.Equal([new ProgramUsage("jogo.exe", 1, 4000, 10)], ProgramMonitor.Rank(UsageKind.Disk, now, before, 2, 8, gpu, 5));
        Assert.Equal([new ProgramUsage("novo.exe", 1, 40, 12)], ProgramMonitor.Rank(UsageKind.Gpu, now, before, 2, 8, gpu, 5));
        Assert.Equal(1000, ProgramMonitor.Rank(UsageKind.Memory, now, before, 2, 8, gpu, 5)[0].Amount);
        Assert.Empty(ProgramMonitor.Rank(UsageKind.Cpu, now, before, 0, 8, gpu, 5));
    }

    [Fact]
    public void Video_por_programa_usa_o_motor_mais_ocupado()
    {
        var by = HardwareUsage.GpuByProcess([("pid_7_luid_0x0_0x1_phys_0_eng_0_engtype_3D", 30), ("pid_7_luid_0x0_0x1_phys_0_eng_5_engtype_VideoDecode", 45), ("outro", 9)]);
        Assert.Equal(45, Assert.Single(by).Value);
        Assert.Equal((0, 0xD3F1u), Native.GpuTemperature.Luid("luid_0x00000000_0x0000D3F1_phys_0"));
        Assert.Null(Native.GpuTemperature.Luid("_Total"));
        Assert.Null(Native.GpuTemperature.FromTenths(0));
        Assert.Equal(41.5, Native.GpuTemperature.FromTenths(415));
    }

    [Fact]
    public void Leitura_real_dos_processos_bate_com_o_dotnet()
    {
        using var me = System.Diagnostics.Process.GetCurrentProcess();
        var mine = Assert.Single(SystemUsage.ReadProcesses(), p => p.Pid == me.Id);
        Assert.InRange(mine.Cpu / 1e7, me.TotalProcessorTime.TotalSeconds - 2, me.TotalProcessorTime.TotalSeconds + 2);
        Assert.Equal(me.StartTime.ToFileTimeUtc(), mine.Started);
        Assert.True(mine.Io > 0);
    }

    [Fact]
    public void Grafico_ao_vivo_cobre_um_minuto()
    {
        var end = new DateTime(2026, 1, 1, 0, 1, 0);
        var p = LiveChart.Layout([new(end.AddSeconds(-60), 0, ""), new(end.AddSeconds(-30), 50, ""), new(end, 200, "")], 100);
        Assert.Equal([new(0, 0), new(0.5, 0.5), new(1, 1)], p);
        Assert.Equal(1 / 1.15, LiveChart.Layout([new(end, 3, "")], 0)[0].Y, 6);
        Assert.Empty(LiveChart.Layout([], 100));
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

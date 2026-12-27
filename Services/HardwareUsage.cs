using System.Diagnostics;
using System.Net.NetworkInformation;
using System.Text.RegularExpressions;
using LiberaEspaco.Models;
using LiberaEspaco.Native;

namespace LiberaEspaco.Services;

/// <summary>Uso da placa de vídeo mais ocupada, memória de vídeo em uso e temperatura em °C (null se o Windows não informa).</summary>
public sealed record GpuUsage(double Percent, long? MemoryUsed, double? Temperature = null);

/// <summary>Uso do disco mais ocupado e o tráfego de todos, em bytes por segundo.</summary>
public sealed record DiskUsage(double Percent, string Busiest, double ReadBps, double WriteBps);

/// <summary>Tráfego do adaptador ligado à internet. Percent null quando a velocidade do link não é conhecida (VPN).</summary>
public sealed record NetworkUsage(double DownMbps, double UpMbps, double? Percent);

public sealed record HardwareSample(GpuUsage? Gpu, DiskUsage? Disk, NetworkUsage? Network, IReadOnlyDictionary<int, double>? GpuByProcess = null);

/// <summary>GPU, disco e rede ao vivo. Cada leitura vale pelo tempo desde a anterior; a primeira não tem valores.</summary>
public sealed partial class HardwareUsage : IDisposable
{
    private readonly PerfCounters _pdh = new();
    private readonly IntPtr _gpu, _gpuMemory, _diskIdle, _diskRead, _diskWrite;
    private bool _first = true;

    public HardwareUsage()
    {
        _gpu = _pdh.Add(@"\GPU Engine(*)\Utilization Percentage");
        _gpuMemory = _pdh.Add(@"\GPU Adapter Memory(*)\Dedicated Usage");
        _diskIdle = _pdh.Add(@"\PhysicalDisk(*)\% Idle Time");
        _diskRead = _pdh.Add(@"\PhysicalDisk(_Total)\Disk Read Bytes/sec");
        _diskWrite = _pdh.Add(@"\PhysicalDisk(_Total)\Disk Write Bytes/sec");
    }

    public HardwareSample Read()
    {
        var network = ReadNetwork();
        var ok = _pdh.Collect() && !_first;
        _first = false;
        if (!ok) return new(null, null, network);
        var (engines, memory) = (PerfCounters.Read(_gpu), PerfCounters.Read(_gpuMemory));
        var gpu = Gpu(engines, memory);
        // com vídeo integrado e placa dedicada, vale a que tem mais memória em uso, como na leitura da memória
        if (gpu is not null && memory.Count > 0) gpu = gpu with { Temperature = GpuTemperature.Read(memory.MaxBy(m => m.Value).Instance) };
        return new(gpu,
            Disk(PerfCounters.Read(_diskIdle), PerfCounters.Read(_diskRead).Sum(v => v.Value), PerfCounters.Read(_diskWrite).Sum(v => v.Value)), network, GpuByProcess(engines));
    }

    [GeneratedRegex(@"luid_\w+?_phys_\d+(_eng_\d+)?")]
    private static partial Regex EngineRx();

    /// <summary>Mesma conta do Gerenciador de Tarefas: soma os programas em cada motor da placa e mostra o motor mais ocupado.</summary>
    internal static GpuUsage? Gpu(IReadOnlyList<(string Instance, double Value)> engines, IReadOnlyList<(string Instance, double Value)> memory)
    {
        if (engines.Count == 0) return null;
        var busiest = engines.GroupBy(e => EngineRx().Match(e.Instance).Value).Max(g => g.Sum(e => e.Value));
        return new(Math.Clamp(busiest, 0, 100), memory.Count == 0 ? null : (long)memory.Max(m => m.Value));
    }

    [GeneratedRegex(@"^pid_(\d+)_")]
    private static partial Regex PidRx();

    /// <summary>Cada programa vale pelo motor que ele mais ocupa, como no Gerenciador de Tarefas.</summary>
    internal static IReadOnlyDictionary<int, double> GpuByProcess(IReadOnlyList<(string Instance, double Value)> engines)
        => engines.Select(e => (Pid: PidRx().Match(e.Instance), e.Value)).Where(e => e.Pid.Success)
            .GroupBy(e => int.Parse(e.Pid.Groups[1].Value)).ToDictionary(g => g.Key, g => Math.Clamp(g.Max(e => e.Value), 0, 100));

    /// <summary>Instâncias como "0 C:" e "1 D: E:"; "_Total" é a média e fica de fora.</summary>
    internal static DiskUsage? Disk(IReadOnlyList<(string Instance, double Value)> idle, double read, double write)
    {
        var disks = idle.Where(d => d.Instance != "_Total").ToList();
        if (disks.Count == 0) return null;
        var (name, value) = disks.MinBy(d => d.Value);
        var space = name.IndexOf(' ');
        return new(Math.Clamp(100 - value, 0, 100), space < 0 ? "" : name[(space + 1)..], read, write);
    }

    // ------------------------------------------------------------------------------------------------ rede

    private NetworkInterface? _nic;
    private double? _linkMbps;
    private (long Down, long Up, long Time)? _last;
    private int _reads;

    private NetworkUsage? ReadNetwork()
    {
        try
        {
            // confere de vez em quando se a conexão mudou de adaptador
            if (_nic is null || _reads++ % 10 == 0)
            {
                var nic = ConnectionInfoService.ActiveInterface();
                if (nic?.Id != _nic?.Id) _last = null;
                _nic = nic;
                _linkMbps = nic is null ? null : ConnectionInfoService.GetCurrent()?.LinkMbps;
            }
            if (_nic is null) return null;
            var s = _nic.GetIPStatistics();
            var now = (s.BytesReceived, s.BytesSent, Stopwatch.GetTimestamp());
            var usage = _last is { } l ? Network(now.BytesReceived - l.Down, now.BytesSent - l.Up, Stopwatch.GetElapsedTime(l.Time).TotalSeconds, _linkMbps) : null;
            _last = now;
            return usage;
        }
        catch (NetworkInformationException) { (_nic, _last) = (null, null); return null; }
    }

    /// <summary>O link vale para cada sentido: o uso é o do sentido mais ocupado.</summary>
    internal static NetworkUsage? Network(long down, long up, double seconds, double? linkMbps)
    {
        if (seconds <= 0 || down < 0 || up < 0) return null; // o contador zerou: o adaptador reiniciou
        double d = down * 8 / seconds / 1e6, u = up * 8 / seconds / 1e6;
        return new(d, u, linkMbps is > 0 ? Math.Min(100, Math.Max(d, u) * 100 / linkMbps.Value) : null);
    }

    public void Dispose() => _pdh.Dispose();
}

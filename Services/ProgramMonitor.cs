using System.Diagnostics;

namespace LiberaEspaco.Services;

/// <summary>O que ordena a lista de programas.</summary>
public enum UsageKind { Memory, Cpu, Gpu, Disk }

/// <summary>Um processo numa leitura. Cpu em intervalos de 100 ns e Io em bytes, somados desde que ele abriu.</summary>
public readonly record struct ProcessSample(int Pid, string Name, long Memory, long Cpu, long Io, long Started);

/// <summary>Quem mais usa cada parte do PC. Processador e disco valem pelo tempo desde a leitura anterior.</summary>
public sealed class ProgramMonitor
{
    private Dictionary<int, ProcessSample> _last = [];
    private long _time;

    public ProgramMonitor() => Store(SystemUsage.ReadProcesses(), Stopwatch.GetTimestamp());

    /// <summary>Todas as listas saem da mesma leitura: trocar de aba não precisa esperar a próxima.</summary>
    public IReadOnlyDictionary<UsageKind, IReadOnlyList<ProgramUsage>> Read(IReadOnlyDictionary<int, double> gpu, int count)
    {
        var now = SystemUsage.ReadProcesses();
        var time = Stopwatch.GetTimestamp();
        var seconds = Stopwatch.GetElapsedTime(_time, time).TotalSeconds;
        var result = Enum.GetValues<UsageKind>().ToDictionary(k => k, k => Rank(k, now, _last, seconds, Environment.ProcessorCount, gpu, count));
        Store(now, time);
        return result;
    }

    private void Store(List<ProcessSample> processes, long time)
    {
        _last = processes.GroupBy(p => p.Pid).ToDictionary(g => g.Key, g => g.First());
        _time = time;
    }

    internal static IReadOnlyList<ProgramUsage> Rank(UsageKind kind, IReadOnlyList<ProcessSample> now, IReadOnlyDictionary<int, ProcessSample> before, double seconds, int threads,
        IReadOnlyDictionary<int, double> gpu, int count)
    {
        return SystemUsage.Group(now.Select(p => (p.Pid, p.Name, kind switch
        {
            UsageKind.Memory => p.Memory,
            UsageKind.Gpu => gpu.GetValueOrDefault(p.Pid),
            UsageKind.Cpu => Since(p, s => s.Cpu) * 100 / 1e7 / Math.Max(1, threads),
            _ => Since(p, s => s.Io),
        })), count);

        // o número do processo pode ter sido reaproveitado por outro programa: a hora de abertura confere
        double Since(ProcessSample p, Func<ProcessSample, long> value)
            => seconds > 0 && before.TryGetValue(p.Pid, out var old) && old.Started == p.Started ? Math.Max(0, value(p) - value(old)) / seconds : 0;
    }
}

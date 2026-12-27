using LiberaEspaco.Models;

namespace LiberaEspaco.Services;

/// <summary>Total de bytes confirmados até um instante da fase.</summary>
public readonly record struct ByteSample(double Seconds, long Bytes);

public enum UsageLevel { Unknown, Poor, Limited, Good }

/// <summary>Contas e critérios do teste de velocidade, sem rede (cobertos por testes).</summary>
public static class SpeedTestMath
{
    /// <summary>Tamanho do download usado no exemplo de tempo (50 GB, um jogo grande).</summary>
    public const double ExampleDownloadBytes = 50e9;

    public static double? Median(IEnumerable<double> values)
    {
        var v = values.Order().ToArray();
        if (v.Length == 0) return null;
        return v.Length % 2 == 1 ? v[v.Length / 2] : (v[v.Length / 2 - 1] + v[v.Length / 2]) / 2;
    }

    /// <summary>Oscilação: média da diferença entre medições seguidas.</summary>
    public static double? Jitter(IReadOnlyList<double> values)
    {
        if (values.Count < 2) return null;
        double sum = 0;
        for (var i = 1; i < values.Count; i++) sum += Math.Abs(values[i] - values[i - 1]);
        return sum / (values.Count - 1);
    }

    /// <summary>Média em Mbps depois do aquecimento. Null se sobrou menos de minWindow segundos para medir.</summary>
    public static double? Throughput(IReadOnlyList<ByteSample> samples, double warmupSeconds, double minWindowSeconds)
    {
        var start = -1;
        for (var i = 0; i < samples.Count; i++)
            if (samples[i].Seconds >= warmupSeconds) { start = i; break; }
        if (start < 0) return null;
        return Rate(samples[start], samples[^1], minWindowSeconds);
    }

    /// <summary>Velocidade ao vivo: só os últimos windowSeconds.</summary>
    public static double LiveRate(IReadOnlyList<ByteSample> samples, double windowSeconds)
    {
        if (samples.Count < 2) return 0;
        var last = samples[^1];
        var i = samples.Count - 2;
        while (i > 0 && last.Seconds - samples[i].Seconds < windowSeconds) i--;
        return Rate(samples[i], last, 0) ?? 0;
    }

    private static double? Rate(ByteSample a, ByteSample b, double minSeconds)
    {
        var seconds = b.Seconds - a.Seconds;
        if (seconds <= 0 || seconds < minSeconds) return null;
        return Math.Max(0, b.Bytes - a.Bytes) * 8 / seconds / 1e6;
    }

    /// <summary>
    /// Tempo gasto dentro do servidor, em ms, somado do cabeçalho Server-Timing ("cfSpeedEdge;dur=4, cfSpeedWorker;dur=25").
    /// É descontado para o ping não incluir o processamento da Cloudflare.
    /// </summary>
    public static double ServerMilliseconds(IEnumerable<string> headers)
    {
        double total = 0;
        foreach (var entry in headers.SelectMany(h => h.Split(',')))
        {
            var parts = entry.Split(';', StringSplitOptions.TrimEntries);
            if (!parts[0].StartsWith("cfSpeed", StringComparison.OrdinalIgnoreCase) && !parts[0].Equals("cfRequestDuration", StringComparison.OrdinalIgnoreCase)) continue;
            foreach (var p in parts.Skip(1))
                if (p.StartsWith("dur=", StringComparison.OrdinalIgnoreCase)
                    && double.TryParse(p.AsSpan(4), System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var ms) && ms > 0)
                    total += ms;
        }
        return total;
    }

    // ------------------------------------------------------------------------------------------------ interpretação

    public static UsageLevel Video4K(double? down) => down switch
    {
        null => UsageLevel.Unknown,
        >= 25 => UsageLevel.Good,
        >= 15 => UsageLevel.Limited,
        _ => UsageLevel.Poor
    };

    public static UsageLevel VideoCalls(double? down, double? up, double? ping, double? jitter)
    {
        if (down is null || up is null || ping is null) return UsageLevel.Unknown;
        var j = jitter ?? 0;
        if (down >= 4 && up >= 4 && ping <= 150 && j <= 30) return UsageLevel.Good;
        return down >= 1.5 && up >= 1.5 && ping <= 300 && j <= 60 ? UsageLevel.Limited : UsageLevel.Poor;
    }

    public static UsageLevel OnlineGames(double? down, double? up, double? ping, double? jitter)
    {
        if (down is null || up is null || ping is null) return UsageLevel.Unknown;
        var j = jitter ?? 0;
        if (down >= 10 && up >= 2 && ping <= 50 && j <= 10) return UsageLevel.Good;
        return down >= 3 && up >= 0.5 && ping <= 100 && j <= 30 ? UsageLevel.Limited : UsageLevel.Poor;
    }

    public static TimeSpan? DownloadTime(double? down) => down is > 0.01 ? TimeSpan.FromSeconds(ExampleDownloadBytes * 8 / (down.Value * 1e6)) : null;

    /// <summary>A rede ocupada aumenta muito o ping (bufferbloat): atrapalha jogo e chamada enquanto alguém baixa algo.</summary>
    public static bool SlowsUnderLoad(double? ping, double? loadedPing) => ping is not null && loadedPing is not null && loadedPing - ping >= 100;

    public static string Headline(double down) => down switch
    {
        >= 100 => L.T("Internet rápida"),
        >= 25 => L.T("Internet boa"),
        >= 10 => L.T("Internet razoável"),
        _ => L.T("Internet lenta")
    };

    /// <summary>Aviso quando a ligação entre o PC e o roteador é o provável limite. Vazio se não for.</summary>
    public static string LinkWarning(ConnectionKind kind, double? linkMbps, double? down)
    {
        if (linkMbps is not > 0) return "";
        if (kind == ConnectionKind.Cable)
        {
            if (linkMbps <= 100) return L.F("O cabo está ligado a {0} e não passa disso. Confira o cabo e a porta do roteador.", FormatLink(linkMbps));
            if (down >= linkMbps * 0.85) return L.F("O teste chegou perto do limite do cabo ({0}). A sua internet pode ser mais rápida.", FormatLink(linkMbps));
        }
        // no Wi-Fi a velocidade real costuma ficar perto da metade da negociada
        if (kind == ConnectionKind.WiFi && down >= linkMbps * 0.45)
            return L.T("O Wi-Fi pode estar limitando o resultado. Teste com cabo ou mais perto do roteador.");
        return "";
    }

    // ------------------------------------------------------------------------------------------------ textos

    public static string FormatMbps(double? mbps) => mbps switch
    {
        null => "–",
        >= 100 => mbps.Value.ToString("N0"),
        >= 10 => mbps.Value.ToString("0.0"),
        _ => mbps.Value.ToString("0.00")
    };

    public static string FormatMs(double? ms) => ms switch
    {
        null => "–",
        >= 10 => ms.Value.ToString("N0"),
        _ => ms.Value.ToString("0.0")
    };

    public static string FormatLink(double? mbps) => mbps switch
    {
        null or <= 0 => L.T("não informado"),
        >= 1000 => (mbps.Value / 1000).ToString("0.##") + " Gbps",
        _ => mbps.Value.ToString("0.#") + " Mbps"
    };

    public static string FormatDuration(TimeSpan? t) => t switch
    {
        null => L.T("não informado"),
        { TotalMinutes: < 1 } => L.T("menos de 1 min"),
        { TotalMinutes: < 59.5 } => L.F("{0} min", Math.Round(t.Value.TotalMinutes)),
        { TotalHours: < 48 } => HoursMinutes(t.Value),
        _ => L.F("{0} dias", Math.Round(t.Value.TotalDays))
    };

    private static string HoursMinutes(TimeSpan t)
    {
        var minutes = (int)Math.Round(t.TotalMinutes);
        return minutes % 60 == 0 ? L.F("{0} h", minutes / 60) : L.F("{0} h {1} min", minutes / 60, minutes % 60);
    }
}

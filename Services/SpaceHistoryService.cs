using System.Globalization;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;

namespace LiberaEspaco.Services;

/// <summary>Espaço de uma unidade em um dia.</summary>
public sealed record SpaceSample(DateOnly Date, long Free, long Total);

public sealed class VolumeHistory
{
    /// <summary>GUID do volume (não muda quando a letra muda) ou, sem ele, a letra.</summary>
    public string Id { get; set; } = "";
    /// <summary>Última letra vista, só para leitura humana do arquivo.</summary>
    public string Name { get; set; } = "";
    public List<SpaceSample> Samples { get; set; } = [];
}

/// <summary>Leitura atual de uma unidade.</summary>
public sealed record VolumeReading(string Id, string Name, long Free, long Total);

/// <summary>Histórico de espaço livre em space-history.json: no máximo uma amostra por dia por unidade, por 180 dias.</summary>
public static class SpaceHistoryService
{
    public const int KeepDays = 180;
    /// <summary>No mesmo dia, só regrava se o espaço livre mudou ao menos isto.</summary>
    private const long RewriteBytes = 100L << 20;

    private static readonly object Gate = new();
    private static readonly JsonSerializerOptions Options = new() { WriteIndented = true, PropertyNamingPolicy = JsonNamingPolicy.CamelCase };

    public static string FilePath => Path.Combine(Log.DataRoot, "space-history.json");

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetVolumeNameForVolumeMountPointW(string mountPoint, StringBuilder name, uint length);

    /// <summary>"C:\" → "\\?\Volume{guid}\"; se o Windows não informar (subst, disco em RAM), devolve "C:".</summary>
    public static string VolumeId(string root)
    {
        var sb = new StringBuilder(64);
        try { if (GetVolumeNameForVolumeMountPointW(root, sb, (uint)sb.Capacity) && sb.Length > 0) return sb.ToString(); }
        catch (Exception ex) { Log.Warn("Identificador do volume " + root + ": " + ex.Message); }
        return root.TrimEnd('\\').ToUpperInvariant();
    }

    /// <summary>Lê o histórico. Arquivo ausente ou corrompido vira lista vazia; null = existe, mas não deu para ler agora (não sobrescrever).</summary>
    public static List<VolumeHistory>? Load(string? path = null)
    {
        path ??= FilePath;
        try
        {
            if (!File.Exists(path)) return [];
            return Clean(JsonSerializer.Deserialize<List<VolumeHistory?>>(File.ReadAllText(path, Encoding.UTF8), Options));
        }
        catch (JsonException ex)
        {
            Log.Warn("space-history.json corrompido, começando de novo: " + ex.Message);
            return [];
        }
        catch (Exception ex)
        {
            Log.Warn("space-history.json não pôde ser lido: " + ex.Message);
            return null;
        }
    }

    /// <summary>Descarta o que não faz sentido e deixa uma amostra por dia, em ordem.</summary>
    private static List<VolumeHistory> Clean(List<VolumeHistory?>? raw) => (raw ?? [])
        .OfType<VolumeHistory>().Where(v => !string.IsNullOrWhiteSpace(v.Id))
        .GroupBy(v => v.Id, StringComparer.OrdinalIgnoreCase)
        .Select(g => new VolumeHistory
        {
            Id = g.Key,
            Name = g.Last().Name ?? "",
            Samples = g.SelectMany(v => v.Samples ?? []).Where(s => s is not null && s.Total > 0 && s.Free >= 0 && s.Free <= s.Total)
                .GroupBy(s => s.Date).Select(d => d.Last()).OrderBy(s => s.Date).ToList()
        }).ToList();

    /// <summary>Soma a leitura de hoje e devolve o histórico de cada unidade (chave = Id), já com o valor atual.</summary>
    public static Dictionary<string, List<SpaceSample>> Record(IReadOnlyList<VolumeReading> readings, DateOnly today, string? path = null)
    {
        path ??= FilePath;
        lock (Gate)
        {
            var loaded = Load(path);
            var history = loaded ?? [];
            var changed = false;
            foreach (var r in readings.Where(r => r.Total > 0 && r.Free >= 0 && r.Free <= r.Total))
            {
                var v = history.FirstOrDefault(h => h.Id.Equals(r.Id, StringComparison.OrdinalIgnoreCase));
                if (v is null) history.Add(v = new VolumeHistory { Id = r.Id });
                v.Name = r.Name;
                var index = v.Samples.FindIndex(s => s.Date == today);
                var sample = new SpaceSample(today, r.Free, r.Total);
                if (index < 0)
                {
                    v.Samples.Add(sample);
                    v.Samples.Sort((a, b) => a.Date.CompareTo(b.Date));
                    changed = true;
                }
                else
                {
                    var old = v.Samples[index];
                    changed |= old.Total != r.Total || Math.Abs(old.Free - r.Free) >= RewriteBytes;
                    v.Samples[index] = sample;
                }
            }
            var limit = today.AddDays(-KeepDays);
            foreach (var v in history) v.Samples.RemoveAll(s => s.Date <= limit);
            history.RemoveAll(v => v.Samples.Count == 0);

            if (changed && loaded is not null) Save(history, path);
            // amostras "do futuro" (relógio que estava errado) ficam no arquivo, mas não entram nas contas
            return history.ToDictionary(v => v.Id, v => v.Samples.Where(s => s.Date <= today).ToList(), StringComparer.OrdinalIgnoreCase);
        }
    }

    private static void Save(List<VolumeHistory> history, string path)
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            var tmp = path + ".tmp";
            File.WriteAllText(tmp, JsonSerializer.Serialize(history, Options), Encoding.UTF8);
            File.Move(tmp, path, true);
        }
        catch (Exception ex) { Log.Error("Falha ao salvar o histórico de espaço", ex); }
    }
}

/// <summary>Contas sobre o histórico de uma unidade (amostras em ordem de data).</summary>
public static class SpaceTrend
{
    /// <summary>Diferença menor que isto conta como estável.</summary>
    public const long StableBytes = 500L << 20;

    public sealed record Change(int Days, long Delta)
    {
        public bool IsStable => Math.Abs(Delta) < StableBytes;
    }

    /// <summary>Só a parte com o mesmo tamanho de unidade: redimensionar a partição não é consumo de espaço.</summary>
    public static List<SpaceSample> SameSize(IReadOnlyList<SpaceSample> samples)
    {
        if (samples.Count == 0) return [];
        var total = samples[^1].Total;
        return samples.Reverse().TakeWhile(s => Math.Abs(s.Total - total) <= total / 100).Reverse().ToList();
    }

    /// <summary>Compara a última amostra com a mais próxima de 7 dias antes; Days é a distância real entre elas.</summary>
    public static Change? Compare(IReadOnlyList<SpaceSample> samples)
    {
        var s = SameSize(samples);
        if (s.Count < 2) return null;
        var last = s[^1];
        var reference = s.Take(s.Count - 1).MinBy(x => Math.Abs(last.Date.DayNumber - x.Date.DayNumber - 7))!;
        return new Change(last.Date.DayNumber - reference.Date.DayNumber, last.Free - reference.Free);
    }

    /// <summary>
    /// Dias até encher, ou null se a tendência não for firme. Firme = nos últimos 30 dias há 10+ amostras cobrindo 14+ dias,
    /// a queda passa de 1 GB e de 1% da unidade, a reta explica 80%+ da variação, as duas metades do período caem
    /// e nenhum salto isolado (um jogo instalado, por exemplo) responde por mais de 40% da queda.
    /// Só vale até 3 vezes o período observado e no máximo 180 dias.
    /// </summary>
    public static int? DaysUntilFull(IReadOnlyList<SpaceSample> samples)
    {
        var s = SameSize(samples);
        if (s.Count == 0) return null;
        var last = s[^1];
        s = s.Where(x => last.Date.DayNumber - x.Date.DayNumber <= 30).ToList();
        if (s.Count < 10) return null;
        var first = s[0];
        var span = last.Date.DayNumber - first.Date.DayNumber;
        if (span < 14) return null;

        double drop = first.Free - last.Free;
        if (drop < Math.Max(1L << 30, last.Total / 100.0)) return null;
        if (s.Zip(s.Skip(1), (a, b) => a.Free - b.Free).Max() > drop * 0.4) return null;
        var middle = s.MinBy(x => Math.Abs(2 * (x.Date.DayNumber - first.Date.DayNumber) - span))!;
        if (first.Free - middle.Free < drop * 0.25 || middle.Free - last.Free < drop * 0.25) return null;

        double mx = s.Average(x => (double)x.Date.DayNumber), my = s.Average(x => (double)x.Free), sxx = 0, sxy = 0, syy = 0;
        foreach (var x in s)
        {
            double dx = x.Date.DayNumber - mx, dy = x.Free - my;
            sxx += dx * dx; sxy += dx * dy; syy += dy * dy;
        }
        if (sxy >= 0 || sxy * sxy / (sxx * syy) < 0.8) return null;
        var days = last.Free / -(sxy / sxx);
        return days <= Math.Min(180, span * 3) ? (int)Math.Round(days) : null;
    }

    // ------------------------------------------------------------------------------------------------ textos

    public static string ChangeText(Change? c)
    {
        if (c is null) return "";
        if (c.IsStable) return c.Days == 1 ? L.T("Estável desde ontem") : L.F("Estável há {0} dias", c.Days);
        var size = Models.Format.Bytes(Math.Abs(c.Delta));
        return c.Delta < 0
            ? c.Days == 1 ? L.F("{0} a menos que ontem", size) : L.F("{0} a menos que há {1} dias", size, c.Days)
            : c.Days == 1 ? L.F("{0} a mais que ontem", size) : L.F("{0} a mais que há {1} dias", size, c.Days);
    }

    public static string ForecastText(int? days) => days switch
    {
        null => "",
        <= 1 => L.T("Nesse ritmo, enche em cerca de 1 dia"),
        < 14 => L.F("Nesse ritmo, enche em cerca de {0} dias", days),
        < 60 => L.F("Nesse ritmo, enche em cerca de {0} semanas", (int)Math.Round(days.Value / 7.0)),
        _ => L.F("Nesse ritmo, enche em cerca de {0} meses", (int)Math.Round(days.Value / 30.0))
    };

    /// <summary>Dia e mês curtos no idioma do aplicativo.</summary>
    public static string DayText(DateOnly d) => L.IsEnglish
        ? d.ToString("MMM d", CultureInfo.InvariantCulture)
        : d.ToString("d MMM", CultureInfo.GetCultureInfo("pt-BR")).TrimEnd('.');
}

using System.Text;
using System.Text.Json;

namespace LiberaEspaco.Services;

/// <summary>O que um disco informava num dia. null = não informado.</summary>
public sealed record DiskSample(DateOnly Date, int? LifeLeft, long? Written, long? Hours, long? Errors, long? Reallocated);

/// <summary>O pior que o usuário já viu (ou foi avisado) sobre um disco: só o que passar disto vira aviso.</summary>
public sealed record DiskSeen(DiskState State, int? LifeLeft, long? Errors, long? Reallocated);

public sealed class DiskRecord
{
    public string Id { get; set; } = "";
    public string Model { get; set; } = "";
    public DiskSeen? Seen { get; set; }
    public List<DiskSample> Samples { get; set; } = [];
}

/// <summary>Histórico da saúde dos discos em disk-history.json: uma leitura por dia por disco, por três anos. Não guarda número de série.</summary>
public static class DiskHistoryService
{
    public const int KeepDays = 3 * 365;
    /// <summary>Antes disso, um ponto de diferença não diz nada sobre o ritmo.</summary>
    public const int MinDays = 30;

    private static readonly object Gate = new();
    private static readonly JsonSerializerOptions Options = new() { WriteIndented = true, PropertyNamingPolicy = JsonNamingPolicy.CamelCase };

    public static string FilePath => Path.Combine(Log.DataRoot, "disk-history.json");

    /// <summary>Modelo e tamanho; discos iguais no mesmo PC são separados pela posição.</summary>
    internal static string IdOf(DiskHealth d, IReadOnlyList<DiskHealth> all)
        => d.Model + "|" + d.Size + (all.Count(o => o.Model == d.Model && o.Size == d.Size) > 1 ? "|" + d.Number : "");

    private static List<DiskRecord>? Load(string path)
    {
        try
        {
            if (!File.Exists(path)) return [];
            var list = JsonSerializer.Deserialize<List<DiskRecord?>>(File.ReadAllText(path, Encoding.UTF8), Options) ?? [];
            return list.OfType<DiskRecord>().Where(r => !string.IsNullOrEmpty(r.Id)).ToList();
        }
        catch (JsonException ex) { Log.Warn("disk-history.json corrompido, começando de novo: " + ex.Message); return []; }
        catch (Exception ex) { Log.Warn("disk-history.json não pôde ser lido: " + ex.Message); return null; } // não sobrescrever
    }

    private static void Save(List<DiskRecord> list, string path)
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            var tmp = path + "." + Environment.ProcessId + ".tmp"; // a conferência diária pode rodar com o programa aberto
            File.WriteAllText(tmp, JsonSerializer.Serialize(list, Options), Encoding.UTF8);
            File.Move(tmp, path, true);
        }
        catch (Exception ex) { Log.Error("Falha ao salvar o histórico dos discos", ex); }
    }

    /// <summary>Guarda a leitura de hoje. No mesmo dia, um valor que faltou (sem administrador) não apaga o que já havia.</summary>
    public static void Record(IReadOnlyList<DiskHealth> disks, DateOnly today, string? path = null) => Update(disks, path, (d, r) =>
    {
        if (d.LifeLeft is null && d.BytesWritten is null && d.PowerOnHours is null) return false;
        var old = r.Samples.FirstOrDefault(s => s.Date == today);
        var sample = new DiskSample(today, d.LifeLeft ?? old?.LifeLeft, d.BytesWritten ?? old?.Written, d.PowerOnHours ?? old?.Hours, d.MediaErrors ?? old?.Errors, d.Reallocated ?? old?.Reallocated);
        if (sample == old) return false;
        r.Samples.RemoveAll(s => s.Date == today || s.Date <= today.AddDays(-KeepDays));
        r.Samples.Add(sample);
        r.Samples.Sort((a, b) => a.Date.CompareTo(b.Date));
        return true;
    });

    /// <summary>O usuário está vendo a página: o estado de agora deixa de ser novidade.</summary>
    public static void MarkSeen(IReadOnlyList<DiskHealth> disks, string? path = null) => Update(disks, path, (d, r) =>
    {
        var seen = DiskWatch.Snapshot(d, r.Seen);
        if (seen == r.Seen) return false;
        r.Seen = seen;
        return true;
    });

    /// <summary>O que piorou desde a última vez, já marcando como avisado.</summary>
    public static IReadOnlyList<DiskAlert> TakeNews(IReadOnlyList<DiskHealth> disks, string? path = null)
    {
        var news = new List<DiskAlert>();
        Update(disks, path, (d, r) =>
        {
            if (DiskWatch.WhatGotWorse(d, r.Seen) is { } reason) news.Add(new(d.Model, reason, d.State));
            var seen = DiskWatch.Snapshot(d, r.Seen);
            if (seen == r.Seen) return false;
            r.Seen = seen;
            return true;
        });
        return news;
    }

    public static IReadOnlyList<DiskSample> SamplesOf(DiskHealth disk, IReadOnlyList<DiskHealth> all, DateOnly today, string? path = null)
    {
        lock (Gate)
            return Load(path ?? FilePath)?.FirstOrDefault(r => r.Id == IdOf(disk, all))?.Samples.Where(s => s.Date <= today).OrderBy(s => s.Date).ToList() ?? [];
    }

    private static void Update(IReadOnlyList<DiskHealth> disks, string? path, Func<DiskHealth, DiskRecord, bool> change)
    {
        path ??= FilePath;
        lock (Gate)
        {
            if (Load(path) is not { } list) return;
            var changed = false;
            foreach (var d in disks.Where(d => d.Model.Length > 0 && d.Kind is not (DiskKind.Usb or DiskKind.Virtual)))
            {
                var id = IdOf(d, disks);
                var record = list.FirstOrDefault(r => r.Id == id);
                var isNew = record is null;
                record ??= new DiskRecord { Id = id, Model = d.Model };
                if (!change(d, record)) continue;
                if (isNew) list.Add(record);
                changed = true;
            }
            if (changed) Save(list, path);
        }
    }

    // ------------------------------------------------------------------------------------------------ ritmo

    /// <summary>Como a vida útil vem caindo, em uma ou duas frases. Vazio quando o disco não informa desgaste.</summary>
    public static string TrendText(DiskHealth disk, IReadOnlyList<DiskSample> samples, DateOnly today)
    {
        if (disk.LifeLeft is not { } left) return "";
        var parts = new List<string>();
        var life = samples.Where(s => s.LifeLeft is not null).ToList();
        var days = life.Count > 0 ? today.DayNumber - life[0].Date.DayNumber : 0;
        var drop = life.Count > 0 ? life[0].LifeLeft!.Value - left : 0;
        if (days < MinDays)
            parts.Add(L.F("Acompanhando desde {0}. Com um mês de leituras aparece quanto a vida útil cai por mês.", (life.Count > 0 ? life[0].Date : today).ToString("d")));
        else if (drop <= 0) parts.Add(L.P(days, "A vida útil não caiu no último {0} dia.", "A vida útil não caiu nos últimos {0} dias."));
        else
        {
            var perMonth = drop / (days / 30.4);
            parts.Add(L.F("Caiu {0}% em {1} dias, cerca de {2}% por mês.", drop, days, perMonth.ToString("0.#")) + " " + L.F("Nesse ritmo, chega ao fim da vida prevista em {0}.", TimeText(left / perMonth / 12)));
        }
        // a média desde novo já serve no primeiro dia, desde que haja desgaste e uso suficientes para medir
        if (drop <= 0 && disk.LifeUsed is >= 2 and <= 100 and var used && disk.PowerOnHours is >= 500 and var hours)
            parts.Add(L.F("Pela média desde novo, gasta 1% a cada {0:N0} horas ligado e ainda aguenta {1} de uso sem desligar.", hours / used, TimeText(left * (double)hours / used / 8766)));
        return string.Join(" ", parts);
    }

    /// <summary>Quanto foi gravado por mês nas leituras guardadas, ou vazio.</summary>
    public static string WrittenText(IReadOnlyList<DiskSample> samples)
    {
        var w = samples.Where(s => s.Written is not null).ToList();
        if (w.Count < 2) return "";
        var days = w[^1].Date.DayNumber - w[0].Date.DayNumber;
        var bytes = w[^1].Written!.Value - w[0].Written!.Value;
        return days < 7 || bytes <= 0 ? "" : L.F("Cerca de {0} gravados por mês.", Models.Format.Bytes((long)(bytes / (days / 30.4))));
    }

    internal static string TimeText(double years) => years switch
    {
        > 20 => L.T("mais de 20 anos"),
        >= 2 => L.F("cerca de {0} anos", Math.Round(years)),
        >= 1 => L.T("pouco mais de 1 ano"),
        _ => L.P(Math.Max(1, (int)Math.Round(years * 12)), "cerca de {0} mês", "cerca de {0} meses"),
    };
}

/// <summary>Decide quando um disco piorou a ponto de avisar. Calor passageiro não conta.</summary>
public static class DiskWatch
{
    private static readonly int[] LifeMarks = [20, 10, 5, 0];

    private static DiskState StateOf(DiskHealth d) => d.OnlyHot ? DiskState.Healthy : d.State;

    /// <summary>O que fica como já visto. Uma leitura incompleta não apaga o que se sabia.</summary>
    internal static DiskSeen Snapshot(DiskHealth d, DiskSeen? old) => new(StateOf(d) == DiskState.NotReported ? old?.State ?? DiskState.NotReported : StateOf(d),
        d.LifeLeft ?? old?.LifeLeft, d.MediaErrors ?? old?.Errors, d.Reallocated ?? old?.Reallocated);

    /// <summary>Motivo do aviso, ou null se nada piorou. Num disco nunca visto, só um problema já presente é notícia.</summary>
    internal static string? WhatGotWorse(DiskHealth d, DiskSeen? seen)
    {
        if (StateOf(d) is DiskState.Attention or DiskState.Critical && StateOf(d) > (seen?.State ?? DiskState.NotReported)) return d.Reasons[0];
        if (seen is null) return null;
        if (d.MediaErrors > seen.Errors) return L.F("Os erros de leitura subiram de {0} para {1}.", seen.Errors, d.MediaErrors);
        if (d.Kind == DiskKind.HardDisk && d.Reallocated > seen.Reallocated) return L.F("Os setores substituídos por defeito subiram de {0} para {1}.", seen.Reallocated, d.Reallocated);
        if (d.LifeLeft is { } left && LifeMarks.Any(m => left <= m && seen.LifeLeft > m)) return L.F("Resta {0}% da vida útil prevista.", left);
        return null;
    }

    // ------------------------------------------------------------------------------------------------ conferência diária

    public const string TaskName = @"\LiberaEspaco\Conferir discos";

    public static bool IsEnabled() => ScheduledCleanup.TaskExists(TaskName);

    /// <summary>Uma vez por dia, ou assim que der se o PC estava desligado no horário. Devolve o erro, ou null.</summary>
    public static string? Enable()
    {
        var start = DateTime.Today.AddHours(12.5);
        return ScheduledCleanup.Register(TaskName, "Confere a saúde dos discos uma vez por dia e avisa se algum piorou.", "--disk-check",
            start < DateTime.Now ? start.AddDays(1) : start, "<ScheduleByDay><DaysInterval>1</DaysInterval></ScheduleByDay>", "PT5M");
    }

    public static string? Disable() => ScheduledCleanup.Unregister(TaskName);

    /// <summary>Executado pela tarefa, sem interface.</summary>
    public static async Task<string> RunAsync()
    {
        var disks = await DiskHealthService.ReadAsync();
        var news = DiskHistoryService.TakeNews(disks);
        var text = Message(news);
        Log.Info("Conferência dos discos: " + (news.Count == 0 ? disks.Count + " lidos, nada piorou." : text.Replace('\n', ' ')));
        if (news.Count > 0) await Native.TrayNotification.ShowAsync(L.P(news.Count, "{0} disco piorou", "{0} discos pioraram"), text, 15);
        return news.Count == 0 ? "nada piorou" : text;
    }

    internal static string Message(IReadOnlyList<DiskAlert> news) => news.Count == 0 ? "" : string.Join("\n", news.Select(n => n.Name + ": " + n.Reason)) + "\n" + L.T("Confira se o seu backup está em dia.");
}

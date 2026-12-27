using LiberaEspaco.Infrastructure;
using LiberaEspaco.Models;
using LiberaEspaco.Services;

namespace LiberaEspaco.ViewModels;

/// <summary>Um número do disco com uma explicação curta embaixo.</summary>
public sealed record DiskFact(string Label, string Value, string Note);

/// <summary>Espaço das partições de um disco.</summary>
public sealed record DiskSpace(long Total, long Free, string Detail);

/// <summary>Cartão de um disco na página Saúde dos discos.</summary>
public sealed class DiskCard : ObservableObject
{
    private readonly DiskHealth _disk;
    private readonly DiskSpace? _space;

    public DiskCard(DiskHealth disk, DiskSpace? space = null, IReadOnlyList<DiskSample>? history = null)
    {
        var today = DateOnly.FromDateTime(DateTime.Now);
        TrendText = string.Join(" ", new[] { DiskHistoryService.TrendText(disk, history ?? [], today), DiskHistoryService.WrittenText(history ?? []) }.Where(t => t.Length > 0));
        _disk = disk;
        _space = space;
        Facts = BuildFacts(disk);
        Checks = BuildChecks(disk);
        var missing = new List<string>();
        if (disk.PowerOnHours is null) missing.Add(L.T("tempo ligado"));
        if (disk.BytesWritten is null) missing.Add(L.T("total gravado"));
        if (disk.UnsafeShutdowns is null) missing.Add(L.T("desligamentos inesperados"));
        if (disk.MediaErrors is null) missing.Add(L.T("erros de leitura"));
        MissingText = HasNumbers && missing.Count > 0 ? L.T("Este disco não informa:") + " " + string.Join(", ", missing) + "." : "";
    }

    public string Model => _disk.Model;
    public string Glyph => _disk.Kind == DiskKind.Usb ? "\uE88E" : "\uEDA2";
    public string Subtitle => string.Join("  •  ", new[]
    {
        DiskHealthService.KindText(_disk.Kind), DiskHealthService.SizeText(_disk.Size), DiskHealthService.LettersText(_disk),
        _disk.Firmware.Length > 0 && Facts.All(f => f.Label != L.T("Firmware")) ? L.T("Firmware") + " " + _disk.Firmware : ""
    }.Where(s => s.Length > 0));

    public DiskState State => _disk.State;
    public string StateText => DiskHealthService.StateText(_disk.State);
    public string Reason => string.Join(" ", _disk.Reasons);
    public bool NeedsBackup => _disk.State is DiskState.Attention or DiskState.Critical;
    public string Advice => _disk.State == DiskState.Critical
        ? L.T("Faça backup agora e planeje trocar o disco.")
        : L.T("Mantenha um backup em dia e acompanhe.");

    /// <summary>Sem nenhum número para mostrar, o cartão traz só o motivo e o espaço.</summary>
    public bool HasNumbers => _disk.LifeLeft is not null || _disk.Temperature is not null || _disk.PowerOnHours is not null || _disk.BytesWritten is not null;
    public bool ShowPlainReason => !HasNumbers && !NeedsBackup;
    public bool ShowRings => HasNumbers || HasSpace;

    // valores usados para ordenar
    public int? LifeLeft => _disk.LifeLeft;
    public int? Temperature => _disk.Temperature;
    public long? PowerOnHours => _disk.PowerOnHours;
    public long Size => _disk.Size;

    // ---------------------------------------------------------------- medidores; sem dado, o anel fica vazio com um traço no meio

    public double LifeValue => _disk.LifeLeft ?? double.NaN;
    public string LifeText => _disk.LifeLeft is { } l ? l + "%" : "–";
    public string LifeNote => _disk.LifeUsed is { } u ? L.F("{0}% já gasto", u) : DiskHealthService.NotReported;

    public double TemperatureValue => _disk.Temperature ?? double.NaN;
    public double TemperatureLimit => DiskHealthRules.TemperatureLimit(_disk);
    public string TemperatureText => _disk.Temperature is { } t ? t + "°" : "–";
    public string TemperatureNote => _disk.Temperature is null ? DiskHealthService.NotReported : L.F("quente a partir de {0} °C", TemperatureLimit);
    public bool IsHot => _disk.Temperature >= TemperatureLimit;

    public bool HasSpace => _space is { Total: > 0 };
    public double SpaceValue => HasSpace ? (_space!.Total - _space.Free) * 100.0 / _space.Total : double.NaN;
    public string SpaceText => HasSpace ? SpaceValue.ToString("0") + "%" : "–";
    public string SpaceNote => HasSpace ? L.F("{0} livres", Format.Bytes(_space!.Free)) : "";
    public string SpaceTip => _space?.Detail ?? "";
    public bool IsFull => HasSpace && SpaceValue > 90;

    // ---------------------------------------------------------------- números

    public IReadOnlyList<DiskFact> Facts { get; }
    /// <summary>Colunas que deixam a última linha cheia, quando dá.</summary>
    public int FactColumns => Facts.Count % 4 != 0 && Facts.Count % 3 == 0 ? 3 : 4;
    public IReadOnlyList<string> Checks { get; }
    public bool HasChecks => Checks.Count > 0;
    public string MissingText { get; }
    /// <summary>Como a vida útil vem caindo.</summary>
    public string TrendText { get; }
    public IReadOnlyList<SmartAttribute> Attributes => _disk.Smart;
    public bool HasAttributes => _disk.Smart.Count > 0;

    private bool _isExpanded;
    public bool IsExpanded { get => _isExpanded; set => Set(ref _isExpanded, value); }

    /// <summary>Só entra o que o disco informou.</summary>
    internal static List<DiskFact> BuildFacts(DiskHealth d)
    {
        var facts = new List<DiskFact>();
        void Add(string label, string value, string note = "") => facts.Add(new(label, value, note));
        string PerDay(long bytes) => d.PowerOnHours is >= 24 and var h ? L.F("{0} por dia ligado", Format.Bytes((long)(bytes / (h / 24.0)))) : "";

        if (d.PowerOnHours is { } hours) Add(L.T("Tempo ligado"), L.P(hours, "{0:N0} hora", "{0:N0} horas"), OnTimeText(hours));
        if (d.BytesWritten is { } written) Add(L.T("Total gravado"), Format.Bytes(written), PerDay(written));
        if (d.BytesRead is { } read) Add(L.T("Total lido"), Format.Bytes(read), PerDay(read));
        if (d.PowerCycles is { } cycles)
            Add(L.T("Vezes que foi ligado"), cycles.ToString("N0"), cycles > 0 && d.PowerOnHours is { } on ? L.F("cerca de {0} h por vez", (on / (double)cycles).ToString("0.#")) : "");
        if (d.UnsafeShutdowns is { } unsafeOffs) Add(L.T("Desligamentos inesperados"), unsafeOffs.ToString("N0"), unsafeOffs == 0 ? L.T("nenhum") : L.T("queda de energia ou travamento"));
        if (d.MediaErrors is { } errors) Add(L.T("Erros de leitura"), errors.ToString("N0"), errors == 0 ? L.T("nenhum registrado") : L.T("não corrigidos pelo disco"));
        if (d.Nvme is { } n) Add(L.T("Blocos de reserva"), n.AvailableSpare + "%", n.SpareThreshold is > 0 and <= 100 ? L.F("mínimo do fabricante: {0}%", n.SpareThreshold) : "");
        if (d.Kind is DiskKind.SataSsd or DiskKind.HardDisk)
        {
            if (d.Reallocated is { } moved) Add(L.T("Setores substituídos"), moved.ToString("N0"), moved == 0 ? L.T("nenhum") : L.T("trocados pela reserva do disco"));
            if (d.Pending is { } pending) Add(L.T("Setores em observação"), pending.ToString("N0"), pending == 0 ? L.T("nenhum") : L.T("podem ser substituídos"));
        }
        // completa a última linha de quadros; senão o firmware vai na linha embaixo do nome
        if (d.Firmware.Length > 0 && facts.Count % 4 == 3) Add(L.T("Firmware"), d.Firmware, L.T("versão do programa interno"));
        return facts;
    }

    internal static string OnTimeText(long hours)
    {
        var days = hours / 24;
        return days < 1 ? "" : days < 60 ? L.P(days, "equivale a {0} dia", "equivale a {0} dias")
            : days < 730 ? L.F("equivale a {0} meses", days / 30)
            : L.F("equivale a {0} anos", (days / 365.0).ToString("0.#"));
    }

    /// <summary>O que foi conferido e está bem. O que está mal aparece no motivo, em destaque.</summary>
    internal static List<string> BuildChecks(DiskHealth d)
    {
        var ok = new List<string>();
        if (d.FailurePredicted == false) ok.Add(L.T("Sem previsão de falha"));
        if (d.Nvme is { CriticalWarning: 0 }) ok.Add(L.T("Sem alertas do fabricante"));
        if (d.Windows?.HealthStatus == 0) ok.Add(L.T("Sem alerta do Windows"));
        if (d.LifeUsed < DiskHealthRules.LifeUsedLimit) ok.Add(L.T("Desgaste normal"));
        if (d.Temperature < DiskHealthRules.TemperatureLimit(d)) ok.Add(L.T("Temperatura normal"));
        if (d.MediaErrors == 0) ok.Add(L.T("Nenhum erro de leitura"));
        return ok;
    }

    /// <summary>Soma das partições com letra. Partições sem letra ficam de fora.</summary>
    public static DiskSpace? ReadSpace(DiskHealth d)
    {
        long total = 0, free = 0;
        var lines = new List<string>();
        foreach (var letter in d.Letters)
        {
            try
            {
                var drive = new DriveInfo(letter + ":");
                if (!drive.IsReady) continue;
                total += drive.TotalSize;
                free += drive.AvailableFreeSpace;
                lines.Add(letter + ":  " + L.F("{0} livres de {1}", Format.Bytes(drive.AvailableFreeSpace), Format.Bytes(drive.TotalSize)));
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        }
        return total > 0 ? new DiskSpace(total, free, string.Join("\n", lines)) : null;
    }
}

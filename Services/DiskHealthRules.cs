namespace LiberaEspaco.Services;

public enum DiskState { NotReported, Healthy, Attention, Critical }
public enum DiskKind { Unknown, Nvme, SataSsd, HardDisk, Usb, Virtual }

/// <summary>Leitura de um disco físico. null = não informado (nunca vira zero).</summary>
public sealed class DiskHealth
{
    public int Number { get; init; }
    public string Model { get; set; } = "";
    public string Firmware { get; set; } = "";
    public int BusType { get; init; }
    public DiskKind Kind { get; set; }
    public long Size { get; init; }
    public int SectorSize { get; init; } = 512;
    public IReadOnlyList<char> Letters { get; init; } = [];

    // o que cada fonte devolveu
    public NvmeHealthLog? Nvme { get; set; }
    public IReadOnlyList<SmartAttribute> Smart { get; set; } = [];
    public AtaStatistics? Statistics { get; set; }
    public TemperatureInfo? TemperatureInfo { get; set; }
    public bool? FailurePredicted { get; set; }
    public WindowsDiskInfo? Windows { get; set; }
    /// <summary>Respostas do sistema, só para o diagnóstico.</summary>
    public List<string> Trace { get; } = [];

    // valores consolidados por DiskHealthRules.Apply
    public int? LifeUsed { get; set; }
    public int? LifeLeft => LifeUsed is { } u ? Math.Clamp(100 - u, 0, 100) : null;
    public int? Temperature { get; set; }
    public long? PowerOnHours { get; set; }
    public long? PowerCycles { get; set; }
    public long? BytesWritten { get; set; }
    public long? BytesRead { get; set; }
    public long? MediaErrors { get; set; }
    public long? UnsafeShutdowns { get; set; }
    public long? Reallocated { get; set; }
    public long? Pending { get; set; }
    public long? Unreadable { get; set; }

    public DiskState State { get; set; }
    public IReadOnlyList<string> Reasons { get; set; } = [];
    /// <summary>A única ressalva é a temperatura de agora.</summary>
    public bool OnlyHot { get; set; }

    /// <summary>O disco entregou dados próprios (SMART), não só a opinião do Windows.</summary>
    public bool HasOwnData => Nvme is not null || Smart.Count > 0 || Statistics is not null;
}

public sealed record DiskAlert(string Name, string Reason, DiskState State);

/// <summary>Consolida as fontes e decide o estado. Regras conservadoras: sem indício claro, não alarma.</summary>
public static class DiskHealthRules
{
    /// <summary>A partir daqui o disco está quente: limite informado por ele ou, na falta, o usual do tipo.</summary>
    public static int TemperatureLimit(DiskHealth d) => d.TemperatureInfo?.Warning ?? d.Kind switch { DiskKind.Nvme => 80, DiskKind.HardDisk => 60, _ => 70 };

    /// <summary>Poucos setores realocados são normais em discos usados.</summary>
    public const long ReallocatedLimit = 10;
    public const int LifeUsedLimit = 90;

    public static DiskKind KindOf(int busType, bool? seekPenalty) => busType switch
    {
        0x11 => DiskKind.Nvme,
        0x07 or 0x0C or 0x0D => DiskKind.Usb,
        0x0E or 0x0F or 0x10 => DiskKind.Virtual,
        _ => seekPenalty switch { true => DiskKind.HardDisk, false => DiskKind.SataSsd, _ => DiskKind.Unknown }
    };

    public static void Apply(DiskHealth d)
    {
        Merge(d);
        Evaluate(d);
    }

    // ---------------------------------------------------------------- valores

    private static void Merge(DiskHealth d)
    {
        if (d.Nvme is { } n)
        {
            d.LifeUsed = n.PercentageUsed;
            d.Temperature = n.TemperatureC;
            d.PowerOnHours = n.PowerOnHours;
            d.PowerCycles = n.PowerCycles;
            d.BytesWritten = n.BytesWritten;
            d.BytesRead = n.BytesRead;
            d.MediaErrors = n.MediaErrors;
            d.UnsafeShutdowns = n.UnsafeShutdowns;
        }
        else if (d.Smart.Count > 0 || d.Statistics is not null) MergeAta(d);

        d.Temperature ??= d.TemperatureInfo?.Current;
        if (d.Windows is { } w)
        {
            if (d.Model.Length == 0) d.Model = w.Model;
            if (w.Firmware.Length > d.Firmware.Length) d.Firmware = w.Firmware;
            d.Temperature ??= w.Temperature;
            if (w.PowerOnHours is > 0) d.PowerOnHours ??= w.PowerOnHours;
            // Wear 0 também aparece quando o disco não informa nada, e em SATA depende do fabricante
            if (w.Wear is > 0 && d.Kind == DiskKind.Nvme) d.LifeUsed ??= w.Wear;
        }
    }

    private static void MergeAta(DiskHealth d)
    {
        var s = d.Statistics;
        var vendor = IsSiliconMotion(d) ? Vendor.SiliconMotion : VendorOf(d.Model);
        var ssd = d.Kind != DiskKind.HardDisk;

        d.PowerOnHours = s?.PowerOnHours ?? Plausible(Raw(d, 9, 24), 200_000);
        d.PowerCycles = s?.PowerCycles ?? Plausible(Raw(d, 12, 32), 10_000_000);
        d.Temperature = Temp(Raw(d, 194, 8)) ?? Temp(Raw(d, 190, 8)) ?? s?.TemperatureC;
        d.Reallocated = Raw(d, 5, 16);
        d.Pending = Plausible(Raw(d, 197, 48), uint.MaxValue);
        d.Unreadable = Plausible(Raw(d, 198, 48), uint.MaxValue);
        d.MediaErrors = s?.UncorrectableErrors ?? (vendor is not (Vendor.Other or Vendor.SiliconMotion) ? Plausible(Raw(d, 187, 48), uint.MaxValue) : null);
        d.UnsafeShutdowns = vendor switch
        {
            Vendor.Samsung => Plausible(Raw(d, 235, 48), 10_000_000),
            Vendor.Crucial or Vendor.Intel or Vendor.Kingston => Plausible(Raw(d, 174, 32), 10_000_000),
            _ => null
        };

        // o log padronizado vale para qualquer marca; atributo de vida útil e de total gravado só nas marcas documentadas
        d.LifeUsed = ssd ? s?.PercentageUsed ?? LifeFromAttribute(d, vendor) : null;
        var (unit, written, read) = vendor switch
        {
            Vendor.Samsung => (512L, 241, 242),
            Vendor.Crucial => (512L, 246, 0),
            Vendor.Intel or Vendor.SiliconMotion => (32L << 20, 241, 242),
            Vendor.Kingston => (1L << 30, 241, 242),
            _ => (0L, 0, 0)
        };
        d.BytesWritten = Times(s?.SectorsWritten, d.SectorSize) ?? (ssd ? Times(Raw(d, written, 48), unit) : null);
        d.BytesRead = Times(s?.SectorsRead, d.SectorSize) ?? (ssd ? Times(Raw(d, read, 48), unit) : null);
    }

    // significado dos atributos por marca conferido no banco do smartmontools (drivedb.h)
    private enum Vendor { Other, Samsung, Crucial, Intel, Kingston, Seagate, SiliconMotion }

    /// <summary>
    /// SSDs de várias marcas usam controlador Silicon Motion. O modelo não diz, mas o conjunto de atributos sim, e dá para
    /// conferir: a vida restante (169) tem de bater com a média de apagamentos (167) sobre o máximo previsto (168).
    /// </summary>
    private static bool IsSiliconMotion(DiskHealth d)
    {
        if (d.Kind == DiskKind.HardDisk || !new[] { 160, 161, 163, 164, 165, 166, 167, 168, 169, 241 }.All(id => d.Smart.Any(a => a.Id == id))) return false;
        long average = Raw(d, 167, 48)!.Value, max = Raw(d, 168, 48)!.Value, left = Raw(d, 169, 48)!.Value;
        return max > 0 && left <= 100 && Math.Abs(Math.Max(0, 100 - average * 100.0 / max) - left) <= 5;
    }

    private static Vendor VendorOf(string model)
    {
        bool Starts(params string[] names) => names.Any(n => model.StartsWith(n, StringComparison.OrdinalIgnoreCase));
        bool Code(string prefix) => Starts(prefix) && model.Length > 2 && char.IsAsciiDigit(model[2]);
        return Starts("Samsung") ? Vendor.Samsung
            : Starts("Crucial", "Micron") || Code("CT") ? Vendor.Crucial
            : Starts("INTEL") ? Vendor.Intel
            : Starts("KINGSTON") ? Vendor.Kingston
            : Starts("Seagate") || Code("ST") ? Vendor.Seagate : Vendor.Other;
    }

    private static int? LifeFromAttribute(DiskHealth d, Vendor vendor)
    {
        if (vendor == Vendor.SiliconMotion) return 100 - (int)Raw(d, 169, 48)!.Value;
        var id = vendor switch { Vendor.Samsung => 177, Vendor.Crucial => 202, Vendor.Intel => 233, Vendor.Kingston => 231, _ => 0 };
        // nessas marcas o valor normalizado começa em 100 e desce; na Kingston só quando o valor cru confirma
        return d.Smart.FirstOrDefault(a => a.Id == id) is { Current: >= 1 and <= 100 } a && (vendor != Vendor.Kingston || a.Raw == a.Current) ? 100 - a.Current : null;
    }

    private static long? Raw(DiskHealth d, int id, int bits)
        => id > 0 && d.Smart.FirstOrDefault(a => a.Id == id) is { } a ? (long)(a.Raw & (1UL << bits) - 1) : null;
    private static long? Plausible(long? v, long max) => v <= max ? v : null;
    private static int? Temp(long? v) => v is >= 5 and <= 110 ? (int)v : null;
    private static long? Times(long? v, long unit) => v is null || unit <= 0 ? null : v > long.MaxValue / unit ? null : v * unit;

    // ---------------------------------------------------------------- estado

    private static void Evaluate(DiskHealth d)
    {
        List<string> critical = [], attention = [];

        if (d.FailurePredicted == true) critical.Add(L.T("O próprio disco prevê uma falha."));
        if (d.Nvme is { } n)
        {
            if ((n.CriticalWarning & 0x08) != 0) critical.Add(L.T("O disco entrou em modo somente leitura."));
            if ((n.CriticalWarning & 0x04) != 0) critical.Add(L.T("O disco informa que perdeu confiabilidade."));
            if ((n.CriticalWarning & 0x01) != 0 || n.SpareThreshold is > 0 and <= 100 && n.AvailableSpare < n.SpareThreshold)
                critical.Add(L.F("A reserva de blocos está em {0}%, abaixo do mínimo do fabricante.", n.AvailableSpare));
            if ((n.CriticalWarning & 0x10) != 0) attention.Add(L.T("A proteção do cache contra queda de energia falhou."));
        }
        // valor normalizado igual ou abaixo do limite, em atributo que o fabricante marca como prenúncio de falha
        foreach (var a in d.Smart.Where(a => a.PreFail && a.Current is > 0 and < 254 && a.Threshold is > 0 and < 254 && a.Current <= a.Threshold))
            critical.Add(L.F("O atributo SMART {0} ({1}) passou do limite do fabricante.", a.Id, a.Name));

        if (d.Windows is { } w)
        {
            if (w.HealthStatus == 2 || w.OperationalStatus.Contains(5)) critical.Add(L.T("O Windows marcou este disco como não íntegro."));
            else if (w.HealthStatus == 1) attention.Add(L.T("O Windows emitiu um aviso para este disco."));
        }

        if (d.LifeUsed >= 100) attention.Add(L.T("O disco passou da vida útil prevista pelo fabricante. Ele pode continuar funcionando."));
        else if (d.LifeUsed >= LifeUsedLimit) attention.Add(L.F("Resta {0}% da vida útil prevista.", d.LifeLeft));

        // em SSD SATA o sentido destes contadores muda de marca para marca: só entram na decisão em HD
        if (d.Kind == DiskKind.HardDisk)
        {
            if (d.Pending > 0) attention.Add(L.P(d.Pending.Value, "{0} setor aguarda realocação.", "{0} setores aguardam realocação."));
            if (d.Unreadable > 0) attention.Add(L.P(d.Unreadable.Value, "{0} setor não pôde ser lido.", "{0} setores não puderam ser lidos."));
            if (d.Reallocated >= ReallocatedLimit) attention.Add(L.F("{0} setores com defeito já foram substituídos.", d.Reallocated));
        }
        if (d.MediaErrors > 0)
            attention.Add(L.P(d.MediaErrors.Value, "O disco registrou {0} erro que não conseguiu corrigir.", "O disco registrou {0} erros que não conseguiu corrigir."));

        var beforeHeat = attention.Count;
        if (d.Temperature >= TemperatureLimit(d)) attention.Add(L.F("Está quente: {0} °C.", d.Temperature));
        else if (d.Nvme is { } hot && (hot.CriticalWarning & 0x02) != 0) attention.Add(L.T("A temperatura está fora da faixa do fabricante."));

        d.OnlyHot = critical.Count == 0 && beforeHeat == 0 && attention.Count > 0;
        if (critical.Count > 0) (d.State, d.Reasons) = (DiskState.Critical, [.. critical, .. attention]);
        else if (attention.Count > 0) (d.State, d.Reasons) = (DiskState.Attention, attention);
        else if (d.HasOwnData) (d.State, d.Reasons) = (DiskState.Healthy, [L.T("Nenhum sinal de problema.")]);
        // sem dados próprios, a palavra do Windows só vale para discos internos (em USB ele diz "íntegro" sem consultar)
        else if (d.Kind is not (DiskKind.Usb or DiskKind.Virtual) && (d.Windows?.HealthStatus == 0 || d.FailurePredicted == false))
            (d.State, d.Reasons) = (DiskState.Healthy, [L.T("O Windows não aponta problema.")]);
        else (d.State, d.Reasons) = (DiskState.NotReported, [d.Kind switch
        {
            DiskKind.Usb => L.T("O adaptador USB não repassa os dados de saúde."),
            DiskKind.Virtual => L.T("Disco virtual não tem dados de saúde."),
            _ => L.T("O disco não informou os dados de saúde.")
        }]);
    }
}

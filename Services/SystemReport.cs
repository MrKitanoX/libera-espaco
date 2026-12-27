using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using LiberaEspaco.Models;

namespace LiberaEspaco.Services;

public sealed record CpuInfo(string Name, int Cores, int Threads);
public sealed record MemoryInfo(long InstalledBytes, IReadOnlyList<MemoryModule> Modules, int Slots);
/// <summary>VramBytes null = não informado. Shared = vídeo integrado, que usa a memória do sistema.</summary>
public sealed record GpuInfo(string Name, long? VramBytes, bool Shared, string DriverVersion, DateTime? DriverDate, bool BasicDriver);
public sealed record BoardInfo(string Maker, string Model, string BiosVersion, DateTime? BiosDate, string PcModel, bool IsPortable);
public sealed record WindowsInfo(string Edition, string Version, string Build, DateTime? InstallDate);
public sealed record MonitorInfo(string Name, int Width, int Height, double Hz, int MaxHz);
/// <summary>SecureBoot: "on", "off", "legacy" ou "" (não informado). Tpm: "2.0", "1.2", "none" ou "".</summary>
public sealed record SecurityInfo(string SecureBoot, string Tpm);

/// <summary>Uma linha da ficha: título, valor principal e detalhes.</summary>
public sealed record SpecRow(string Glyph, string Label, string Value, IReadOnlyList<string> Lines)
{
    public string Detail => string.Join(Environment.NewLine, Lines);
    public string ToolTip { get; init; } = "";
}

public sealed record SystemAdvice(string Text, bool IsWarn);

/// <summary>Dados da ficha e a montagem dos textos. Campo null = ainda não lido ou não informado.</summary>
public sealed record SystemReport
{
    public CpuInfo? Cpu { get; init; }
    public MemoryInfo? Memory { get; init; }
    public IReadOnlyList<GpuInfo> Gpus { get; init; } = [];
    public BoardInfo? Board { get; init; }
    public WindowsInfo? Windows { get; init; }
    public IReadOnlyList<MonitorInfo> Monitors { get; init; } = [];
    public SecurityInfo? Security { get; init; }
    /// <summary>Monitores, Secure Boot e TPM chegam depois.</summary>
    public bool IsPartial { get; init; }

    private static string Unknown => L.T("não informado");

    public IReadOnlyList<SpecRow> Rows()
    {
        var rows = new List<SpecRow>();
        if (Board?.PcModel is { Length: > 0 } pc) rows.Add(new("\uE7F8", L.T("Modelo"), pc, []));

        rows.Add(new("\uE950", L.T("Processador"), Cpu?.Name is { Length: > 0 } c ? c : Unknown,
            Cpu is { Cores: > 0 } ? [L.P(Cpu.Cores, "{0} núcleo", "{0} núcleos") + ", " + L.P(Cpu.Threads, "{0} thread", "{0} threads")] : []));

        rows.Add(MemoryRow());

        foreach (var g in Gpus) rows.Add(new("\uE7FC", L.T("Placa de vídeo"), g.Name, GpuLines(g)));
        if (Gpus.Count == 0) rows.Add(new("\uE7FC", L.T("Placa de vídeo"), Unknown, []));

        rows.Add(Monitors.Count switch
        {
            0 => new("\uE7F4", L.T("Monitor"), IsPartial ? L.T("Lendo…") : Unknown, []),
            1 => new("\uE7F4", L.T("Monitor"), Monitors[0].Name, [ModeText(Monitors[0])]),
            _ => new("\uE7F4", L.T("Monitores"), L.F("{0} em uso", Monitors.Count), Monitors.Select(m => m.Name + ": " + ModeText(m)).ToList())
        });

        var board = (Board?.Maker + " " + Board?.Model).Trim();
        var bios = Board is null || Board.BiosVersion.Length == 0 ? "BIOS: " + Unknown
            : Board.BiosDate is { } bd ? L.F("BIOS {0} de {1}", Board.BiosVersion, bd.ToString("d")) : "BIOS " + Board.BiosVersion;
        rows.Add(new("\uE964", L.T("Placa-mãe"), board.Length > 0 ? board : Unknown, [bios]));

        var win = Windows is null ? "" : (Windows.Edition + " " + Windows.Version).Trim();
        var winLines = new List<string>();
        if (Windows is { Build.Length: > 0 }) winLines.Add(L.F("Compilação {0}", Windows.Build));
        if (Windows?.InstallDate is { } id) winLines.Add(L.F("Instalado em {0}", id.ToString("d")));
        rows.Add(new("\uE770", "Windows", win.Length > 0 ? win : Unknown, winLines) { ToolTip = L.T("Uma atualização grande do Windows renova a data de instalação.") });

        rows.Add(new("\uE72E", L.T("Segurança"), IsPartial ? L.T("Lendo…") : SecureBootText(Security?.SecureBoot), IsPartial ? [] : [TpmText(Security?.Tpm)]));
        return rows;
    }

    private SpecRow MemoryRow()
    {
        const string glyph = "\uEEA0";
        if (Memory is null || Memory.InstalledBytes <= 0) return new(glyph, L.T("Memória"), Unknown, []);
        var mods = Memory.Modules;
        var types = mods.Select(m => m.Type).Where(t => t.Length > 0).Distinct().ToList();
        var value = Format.Bytes(Memory.InstalledBytes) + (types.Count == 1 ? " " + types[0] : "");
        var speeds = mods.Select(m => m.ConfiguredSpeed).Where(s => s > 0).Distinct().ToList();
        if (speeds.Count == 1) value += L.F(" a {0} MT/s", speeds[0]);
        var lines = new List<string>();
        if (mods.Count > 0 && mods.All(m => m.Soldered)) lines.Add(L.T("Soldada na placa"));
        else
        {
            if (Memory.Slots >= mods.Count && mods.Count > 0) lines.Add(L.F("{0} de {1} slots em uso", mods.Count, Memory.Slots));
            lines.AddRange(mods.Select(ModuleText));
        }
        return new(glyph, L.T("Memória"), value, lines);
    }

    private static string ModuleText(MemoryModule m)
    {
        var what = string.Join(" ", new[] { m.Bytes > 0 ? Format.Bytes(m.Bytes) : "", m.Manufacturer, m.PartNumber }.Where(s => s.Length > 0));
        if (what.Length == 0) what = Unknown;
        return m.Slot.Length > 0 ? m.Slot + ": " + what : what;
    }

    private static List<string> GpuLines(GpuInfo g)
    {
        var lines = new List<string>
        {
            g.Shared ? L.T("Usa a memória do sistema") : g.VramBytes is { } v ? L.F("{0} de VRAM", VramText(v)) : L.F("VRAM: {0}", Unknown)
        };
        if (g.DriverVersion.Length > 0)
            lines.Add(g.DriverDate is { } d ? L.F("Driver {0} de {1}", g.DriverVersion, d.ToString("d")) : L.F("Driver {0}", g.DriverVersion));
        return lines;
    }

    /// <summary>O driver desconta uma pequena reserva (15,9 GB numa placa de 16); acima de 1 GB mostra o valor comercial.</summary>
    public static string VramText(long bytes)
    {
        const double gb = 1L << 30;
        var r = Math.Round(bytes / gb);
        return r >= 1 && Math.Abs(bytes / gb - r) <= 0.15 ? r.ToString("0") + " GB" : Format.Bytes(bytes);
    }

    private static string ModeText(MonitorInfo m) => m.Width + " × " + m.Height + (m.Hz > 0 ? L.F(" a {0} Hz", HzText(m.Hz)) : "");

    private static string HzText(double hz) => Math.Abs(hz - Math.Round(hz)) < 0.1 ? Math.Round(hz).ToString("0") : hz.ToString("0.#");

    private static string SecureBootText(string? s) => s switch
    {
        "on" => L.T("Secure Boot ligado"),
        "off" => L.T("Secure Boot desligado"),
        "legacy" => L.T("Secure Boot indisponível (inicialização em modo BIOS)"),
        _ => L.F("Secure Boot: {0}", Unknown)
    };

    private static string TpmText(string? s) => s switch
    {
        "none" => L.T("TPM não encontrado"),
        { Length: > 0 } v => "TPM " + v,
        _ => L.F("TPM: {0}", Unknown)
    };

    /// <summary>Só o que dá para afirmar pelos dados lidos.</summary>
    public IReadOnlyList<SystemAdvice> Advices(TimeSpan uptime)
    {
        var list = new List<SystemAdvice>();
        var portable = Board?.IsPortable ?? true;

        if (Gpus.Any(g => g.BasicDriver))
            list.Add(new(L.T("A placa de vídeo está com o driver básico do Windows. Instale o driver do fabricante."), true));

        if (!portable && Memory is { Modules.Count: > 0 } mem)
        {
            var rated = mem.Modules.Select(m => SmbiosMemory.RatedSpeed(m.PartNumber)).ToList();
            var now = mem.Modules.Select(m => m.ConfiguredSpeed).Distinct().ToList();
            if (rated.All(r => r is not null) && now.Count == 1 && now[0] > 0)
            {
                var nominal = rated.Min()!.Value;
                // metade exata = a BIOS informou o clock, não a velocidade: nesse caso não dá para afirmar nada
                var isHalf = Math.Abs(now[0] * 2 - nominal) <= nominal * 0.02;
                if (nominal >= now[0] * 1.05 && !isHalf)
                    list.Add(new(L.F("A memória está a {0} MT/s, mas os pentes são de {1} MT/s. Confira o perfil XMP ou EXPO na BIOS.", now[0], nominal), true));
            }
            if (mem.Modules.Count == 1 && mem.Slots >= 2 && !mem.Modules[0].Soldered)
                list.Add(new(L.T("Só há um pente de memória, em canal único. Dois pentes iguais dobram a largura de banda."), false));
        }

        if (!portable)
            foreach (var m in Monitors.Where(m => m.Hz > 0 && m.MaxHz >= m.Hz + 10))
                list.Add(new(L.F("{0} está a {1} Hz e aceita {2} Hz nesta resolução. Mude nas configurações de tela do Windows.", m.Name, HzText(m.Hz), m.MaxHz), false));

        if (uptime.TotalDays >= 14)
            list.Add(new(L.F("O Windows não é reiniciado há {0} dias. Reiniciar pode resolver lentidão.", (int)uptime.TotalDays), false));
        return list;
    }

    /// <summary>Texto para suporte. Não leva nome do PC, do usuário, número de série nem chave.</summary>
    public string ToText(TimeSpan uptime)
    {
        var sb = new StringBuilder();
        sb.AppendLine(L.T("Ficha do computador"));
        sb.AppendLine();
        foreach (var r in Rows())
        {
            sb.Append(r.Label).Append(": ").AppendLine(r.Value);
            foreach (var l in r.Lines) sb.Append("  ").AppendLine(l);
        }
        sb.Append(L.T("Tempo ligado")).Append(": ").AppendLine(UptimeText(uptime));
        return sb.ToString();
    }

    public static string UptimeText(TimeSpan t)
        => t.TotalDays >= 1 ? L.P((int)t.TotalDays, "{0} dia", "{0} dias") + " " + t.Hours + " h"
            : t.TotalHours >= 1 ? t.Hours + " h " + t.Minutes + " min"
            : t.Minutes + " min";

    // ------------------------------------------------------------------------------------------------ limpeza e conversão

    private static readonly HashSet<string> Placeholders = new(StringComparer.OrdinalIgnoreCase)
    {
        "To be filled by O.E.M.", "To be filled by OEM", "O.E.M.", "OEM", "Default string", "System Product Name", "System manufacturer", "System Version", "Not Applicable",
        "Not Specified", "Not Available", "N/A", "None", "Unknown", "Undefined", "INVALID", "Empty", "NO DIMM", "[Empty]", "x.x", "Type1ProductConfigId"
    };

    /// <summary>Tira espaços repetidos e os textos de fábrica que não dizem nada.</summary>
    public static string Clean(string? s)
    {
        var t = Regex.Replace(s ?? "", @"[\s\0]+", " ").Trim();
        return Placeholders.Contains(t) ? "" : t;
    }

    public static string CleanCpuName(string s)
    {
        var t = Regex.Replace(s, @"\((R|TM|C)\)", "", RegexOptions.IgnoreCase);
        t = Regex.Replace(t, @"\s+(\d+-Core Processor|CPU( @.*)?)\s*$", "", RegexOptions.IgnoreCase);
        return Clean(t);
    }

    public static string CleanMaker(string s)
        => Regex.Replace(Clean(s), @"[\s,]+(COMPUTER INC\.?|Inc\.?|Co\.?,? ?Ltd\.?|Corporation|Corp\.?|Technology( Co\.?,? ?Ltd\.?)?)$", "", RegexOptions.IgnoreCase).Trim();

    /// <summary>Versão que a NVIDIA mostra (32.0.16.2147 → 621.47); as outras ficam como estão.</summary>
    public static string FriendlyDriverVersion(string version, bool nvidia)
    {
        var p = version.Split('.');
        if (!nvidia || p.Length != 4 || !p.All(x => x.Length > 0 && x.All(char.IsAsciiDigit))) return version;
        var d = p[2] + p[3].PadLeft(4, '0');
        return d.Length < 5 ? version : d[^5..^2].TrimStart('0') + "." + d[^2..];
    }

    /// <summary>Datas do registro vêm como mês-dia-ano, em qualquer idioma.</summary>
    public static DateTime? ParseUsDate(string s)
        => DateTime.TryParseExact(s.Trim(), ["M-d-yyyy", "M/d/yyyy", "M/d/yy"], CultureInfo.InvariantCulture, DateTimeStyles.None, out var d) && d.Year is > 1990 and < 2100 ? d : null;

    /// <summary>O registro ainda diz "Windows 10" no Windows 11.</summary>
    public static string WindowsEdition(string productName, int build, bool server)
        => !server && build >= 22000 ? productName.Replace("Windows 10", "Windows 11", StringComparison.Ordinal) : productName;

    /// <summary>Vídeo integrado da Intel: o valor de memória dedicada do driver não significa nada.</summary>
    public static bool IsIntelIntegrated(string deviceId, string name)
        => deviceId.Contains("VEN_8086", StringComparison.OrdinalIgnoreCase)
           && !Regex.IsMatch(name.Replace("(TM)", "").Replace("(R)", ""), @"Arc\s+(Pro\s+)?[AB](?!3[79]0\b)\d{2,3}M?\b", RegexOptions.IgnoreCase);
}

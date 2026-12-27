using System.Text;
using System.Text.RegularExpressions;

namespace LiberaEspaco.Services;

/// <summary>Um pente de memória. Velocidades em MT/s; 0 = a BIOS não informou.</summary>
public sealed record MemoryModule(string Slot, long Bytes, string Type, int Speed, int ConfiguredSpeed, string Manufacturer, string PartNumber, bool Soldered);

/// <summary>Leitura dos pentes na tabela SMBIOS (estruturas do tipo 17). O número de série nunca é lido.</summary>
public static class SmbiosMemory
{
    /// <summary>raw: saída de GetSystemFirmwareTable('RSMB'). Devolve os pentes e o total de slots, contando os vazios.</summary>
    public static (List<MemoryModule> Modules, int Slots) Parse(byte[] raw)
    {
        var modules = new List<MemoryModule>();
        var slots = 0;
        if (raw.Length < 8) return (modules, 0);
        var end = (int)Math.Min(raw.Length, 8L + BitConverter.ToUInt32(raw, 4));
        var pos = 8;
        while (pos + 4 <= end)
        {
            var type = raw[pos];
            var len = raw[pos + 1];
            if (len < 4 || pos + len > end) break;
            // depois da parte fixa vêm os textos, terminados por dois zeros
            var strings = new List<string>();
            var p = pos + len;
            if (p + 1 < end && raw[p] == 0 && raw[p + 1] == 0) p += 2;
            else
            {
                while (p < end && raw[p] != 0)
                {
                    var s = p;
                    while (p < end && raw[p] != 0) p++;
                    strings.Add(Encoding.Latin1.GetString(raw, s, p - s).Trim());
                    p++;
                }
                p++;
            }
            if (type == 127) break;
            if (type == 17 && len >= 0x15) ReadDevice(raw.AsSpan(pos, len), strings, modules, ref slots);
            pos = p;
        }
        return (modules, slots);
    }

    private static void ReadDevice(ReadOnlySpan<byte> d, List<string> strings, List<MemoryModule> modules, ref int slots)
    {
        var kind = d[0x12];
        if (kind == 0x09) return; // chip da BIOS, não é memória do sistema
        slots++;
        long size = Word(d, 0x0C);
        if (size == 0) return;
        long bytes = size switch
        {
            0xFFFF => 0,
            0x7FFF => (long)(Dword(d, 0x1C) & 0x7FFFFFFF) << 20,
            _ => (size & 0x8000) != 0 ? (size & 0x7FFF) << 10 : size << 20
        };
        var type = TypeName(kind);
        var slot = Join(Text(d, 0x10, strings), Text(d, 0x11, strings));
        var maker = Text(d, 0x17, strings);
        if (Regex.IsMatch(maker, "^(0x)?[0-9A-Fa-f]{4,}$")) maker = ""; // código JEDEC cru
        modules.Add(new MemoryModule(slot, bytes, type,
            NormalizeSpeed(Speed(d, 0x15, 0x54), type), NormalizeSpeed(Speed(d, 0x20, 0x58), type),
            maker, Text(d, 0x1A, strings), d[0x0E] is 0x0B or 0x10));
    }

    private static int Word(ReadOnlySpan<byte> d, int o) => o + 2 <= d.Length ? d[o] | d[o + 1] << 8 : 0;
    private static uint Dword(ReadOnlySpan<byte> d, int o) => o + 4 <= d.Length ? BitConverter.ToUInt32(d.Slice(o, 4)) : 0;
    private static int Speed(ReadOnlySpan<byte> d, int o, int extended)
        => Word(d, o) is var w && w == 0xFFFF ? (int)(Dword(d, extended) & 0x7FFFFFFF) : w;

    private static string Text(ReadOnlySpan<byte> d, int o, List<string> strings)
    {
        if (o >= d.Length || d[o] == 0 || d[o] > strings.Count) return "";
        return SystemReport.Clean(strings[d[o] - 1]);
    }

    private static string Join(string slot, string bank)
        => slot.Length == 0 ? bank : bank.Length == 0 || slot.Contains(bank, StringComparison.OrdinalIgnoreCase) ? slot : slot + " (" + bank + ")";

    private static string TypeName(byte t) => t switch
    {
        0x12 => "DDR", 0x13 => "DDR2", 0x18 => "DDR3", 0x1A => "DDR4", 0x1B => "LPDDR", 0x1C => "LPDDR2", 0x1D => "LPDDR3", 0x1E => "LPDDR4",
        0x22 => "DDR5", 0x23 => "LPDDR5", _ => ""
    };

    /// <summary>Algumas BIOS gravam o clock (metade) no lugar da taxa de transferência; abaixo do mínimo do tipo, dobra.</summary>
    public static int NormalizeSpeed(int speed, string type) => type switch
    {
        "DDR4" when speed is > 800 and < 2133 => speed * 2,
        "DDR5" when speed is > 1600 and < 3200 => speed * 2,
        _ => speed
    };

    /// <summary>Velocidade anunciada no código das linhas vendidas com XMP/EXPO; null quando o código não é conhecido.</summary>
    public static int? RatedSpeed(string partNumber)
    {
        var pn = partNumber.Trim().ToUpperInvariant();
        foreach (var pattern in new[]
                 {
                     @"^F[45]-(\d{4})[A-Z]",                   // G.Skill
                     @"^CM[A-Z]{1,2}\d+GX[45]M\d[A-Z](\d{4})", // Corsair, código do kit
                     @"^CM[A-Z]{1,2}5X\d+G\d[A-Z](\d{2})[A-Z]", // Corsair DDR5, código do pente
                     @"^KF[45](\d{2})[CRS]",                   // Kingston Fury
                     @"^BL\d+G(\d{2})C"                        // Crucial Ballistix
                 })
        {
            var m = Regex.Match(pn, pattern);
            if (!m.Success) continue;
            var n = int.Parse(m.Groups[1].Value);
            if (n < 100)
                n = n switch { 21 => 2133, 26 => 2666, 29 => 2933, 37 => 3733, 42 => 4266, 46 => 4600, _ => n * 100 };
            return n is >= 2133 and <= 12000 ? n : null;
        }
        return null;
    }
}

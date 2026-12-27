using System.Buffers.Binary;
using System.Text;
using System.Text.Json;

namespace LiberaEspaco.Services;

public sealed record DeviceDescriptor(string Model, string Firmware, int BusType, bool Removable);

/// <summary>Página SMART/Health do NVMe. Vida usada pode passar de 100.</summary>
public sealed record NvmeHealthLog(byte CriticalWarning, int? TemperatureC, int AvailableSpare, int SpareThreshold, int PercentageUsed,
    long BytesRead, long BytesWritten, long PowerCycles, long PowerOnHours, long UnsafeShutdowns, long MediaErrors);

public sealed record TemperatureInfo(int? Current, int? Warning, int? Critical);

/// <summary>Atributo SMART ATA. Raw são os 48 bits crus, cujo significado depende do fabricante.</summary>
public sealed record SmartAttribute(byte Id, bool PreFail, byte Current, byte Worst, ulong Raw, byte? Threshold)
{
    public string RawText => Raw.ToString("N0");
    public string ThresholdText => Threshold?.ToString() ?? "–";
    public string Name => DiskParsing.AttributeName(Id);
}

/// <summary>Estatísticas padronizadas do ATA (log 04h), iguais em qualquer fabricante.</summary>
public sealed record AtaStatistics(int? PercentageUsed, long? PowerOnHours, long? PowerCycles, long? SectorsWritten, long? SectorsRead, long? UncorrectableErrors, int? TemperatureC);

/// <summary>O que o Windows informa sobre o disco (MSFT_PhysicalDisk e MSFT_StorageReliabilityCounter).</summary>
public sealed record WindowsDiskInfo(int Number, string Model, string Firmware, int? HealthStatus, IReadOnlyList<int> OperationalStatus,
    int? Wear, int? Temperature, int? PowerOnHours, long? UncorrectedErrors);

/// <summary>Análise dos bytes e textos devolvidos pelos discos. Sem acesso a hardware.</summary>
public static class DiskParsing
{
    // ---------------------------------------------------------------- estruturas do Windows

    public static DeviceDescriptor? ParseDescriptor(byte[]? b)
    {
        if (b is null || b.Length < 32) return null;
        var vendor = AsciiAt(b, I32(b, 12));
        var product = AsciiAt(b, I32(b, 16));
        // em SATA o fabricante costuma vir vazio ou repetido no modelo
        var model = vendor.Length == 0 || vendor.Equals("ATA", StringComparison.OrdinalIgnoreCase) || vendor.Equals("NVMe", StringComparison.OrdinalIgnoreCase)
                    || product.StartsWith(vendor, StringComparison.OrdinalIgnoreCase) ? product : (vendor + " " + product).Trim();
        return new DeviceDescriptor(model, AsciiAt(b, I32(b, 20)), I32(b, 28), b[10] != 0);
    }

    private static string AsciiAt(byte[] b, int offset)
    {
        if (offset <= 0 || offset >= b.Length) return "";
        var end = Array.IndexOf(b, (byte)0, offset);
        var raw = Encoding.ASCII.GetString(b, offset, (end < 0 ? b.Length : end) - offset);
        return string.Join(' ', new string(raw.Where(c => c is >= ' ' and < (char)127).ToArray()).Split(' ', StringSplitOptions.RemoveEmptyEntries));
    }

    /// <summary>true = disco com partes móveis (HD); null = não informado.</summary>
    public static bool? ParseSeekPenalty(byte[]? b) => b is null || b.Length < 9 ? null : b[8] != 0;

    public static (long Size, int SectorSize) ParseGeometry(byte[]? b)
        => b is null || b.Length < 32 ? (0, 512) : (BinaryPrimitives.ReadInt64LittleEndian(b.AsSpan(24)), I32(b, 20) is > 0 and var s ? s : 512);

    public static IReadOnlyList<int> ParseExtents(byte[]? b)
    {
        if (b is null || b.Length < 8) return [];
        var list = new List<int>();
        for (var i = 0; i < I32(b, 0) && 8 + i * 24 + 24 <= b.Length; i++) list.Add(I32(b, 8 + i * 24));
        return list.Distinct().ToList();
    }

    /// <summary>STORAGE_TEMPERATURE_DATA_DESCRIPTOR, já em Celsius. 0x8000 significa não informado.</summary>
    public static TemperatureInfo? ParseTemperature(byte[]? b)
    {
        if (b is null || b.Length < 24) return null;
        int? current = null;
        for (var i = 0; i < BinaryPrimitives.ReadUInt16LittleEndian(b.AsSpan(12)) && 24 + i * 16 + 16 <= b.Length && current is null; i++)
            current = Celsius(BinaryPrimitives.ReadInt16LittleEndian(b.AsSpan(24 + i * 16 + 2)));
        return new TemperatureInfo(current, Limit(BinaryPrimitives.ReadInt16LittleEndian(b.AsSpan(10))), Limit(BinaryPrimitives.ReadInt16LittleEndian(b.AsSpan(8))));

        static int? Limit(int v) => v is >= 40 and <= 130 ? v : null;
    }

    /// <summary>Zero e valores absurdos são tratados como não informados.</summary>
    private static int? Celsius(int v) => v is > 0 and <= 125 or < 0 and >= -40 ? v : null;

    /// <summary>true = o próprio disco prevê falha. Attributes: bytes SMART que acompanham a resposta em discos ATA.</summary>
    public static (bool Failing, byte[] Data)? ParsePredictFailure(byte[]? b) => b is null || b.Length < 4 ? null : (I32(b, 0) != 0, b[4..]);

    // ---------------------------------------------------------------- NVMe

    public static NvmeHealthLog? ParseNvmeDescriptor(byte[]? b)
    {
        if (b is null || b.Length < 48) return null;
        if (I32(b, 0) != 48 || I32(b, 4) != 48) return null;    // Version e Size do descritor
        long offset = BinaryPrimitives.ReadUInt32LittleEndian(b.AsSpan(24)), length = BinaryPrimitives.ReadUInt32LittleEndian(b.AsSpan(28));
        if (offset < 40 || length < 512 || 8 + offset + 512 > b.Length) return null;
        return ParseNvmeHealth(b.AsSpan((int)(8 + offset), 512));
    }

    public static NvmeHealthLog? ParseNvmeHealth(ReadOnlySpan<byte> s)
    {
        if (s.Length < 512 || s[..512].IndexOfAnyExcept((byte)0) < 0) return null;
        var kelvin = BinaryPrimitives.ReadUInt16LittleEndian(s[1..]);
        return new NvmeHealthLog(s[0], kelvin == 0 ? null : Celsius(kelvin - 273), s[3], s[4], s[5],
            Counter(s[32..], 512_000), Counter(s[48..], 512_000), Counter(s[112..]), Counter(s[128..]), Counter(s[144..]), Counter(s[160..]));
    }

    /// <summary>Contador de 128 bits; satura em long.MaxValue em vez de estourar.</summary>
    private static long Counter(ReadOnlySpan<byte> s, uint unit = 1)
    {
        var v = BinaryPrimitives.ReadUInt128LittleEndian(s);
        return v > (UInt128)(long.MaxValue / unit) ? long.MaxValue : (long)v * unit;
    }

    // ---------------------------------------------------------------- SMART ATA

    /// <summary>Setor SMART de 512 bytes: a soma de todos os bytes tem de dar zero.</summary>
    public static bool ChecksumOk(ReadOnlySpan<byte> s)
    {
        if (s.Length < 512) return false;
        byte sum = 0;
        foreach (var x in s[..512]) sum += x;
        return sum == 0;
    }

    public static IReadOnlyList<SmartAttribute> ParseSmart(byte[]? data, byte[]? thresholds)
    {
        if (data is null || !ChecksumOk(data)) return [];
        var limits = new Dictionary<byte, byte>();
        if (thresholds is not null && ChecksumOk(thresholds))
            for (var i = 2; i < 2 + 30 * 12; i += 12) if (thresholds[i] != 0) limits[thresholds[i]] = thresholds[i + 1];
        var list = new List<SmartAttribute>();
        for (var i = 2; i < 2 + 30 * 12; i += 12)
        {
            if (data[i] == 0) continue;
            ulong raw = 0;
            for (var j = 5; j >= 0; j--) raw = raw << 8 | data[i + 5 + j];
            list.Add(new SmartAttribute(data[i], (data[i + 1] & 1) != 0, data[i + 3], data[i + 4], raw, limits.TryGetValue(data[i], out var t) ? t : null));
        }
        return list;
    }

    /// <summary>Quantos setores tem um log SMART, lido do diretório de logs (endereço 0).</summary>
    public static int SmartLogSectors(byte[]? directory, byte address)
        => directory is null || directory.Length < 512 ? 0 : BinaryPrimitives.ReadUInt16LittleEndian(directory.AsSpan(address * 2));

    /// <summary>Log 04h (Device Statistics): páginas de 512 bytes em sequência.</summary>
    public static AtaStatistics? ParseStatistics(byte[]? b)
    {
        if (b is null) return null;
        var r = new AtaStatistics((int?)Stat(b, 7, 8, 1), Stat(b, 1, 16, 4), Stat(b, 1, 8, 4), Stat(b, 1, 24, 6), Stat(b, 1, 40, 6), Stat(b, 4, 8, 4),
            Stat(b, 5, 8, 1) is { } t ? Celsius((sbyte)t) : null);
        return r == new AtaStatistics(null, null, null, null, null, null, null) ? null : r;
    }

    private static long? Stat(byte[] b, int page, int offset, int size)
    {
        var start = page * 512;
        if (b.Length < start + 512 || b[start + 2] != page || BinaryPrimitives.ReadUInt16LittleEndian(b.AsSpan(start)) == 0) return null;
        var q = BinaryPrimitives.ReadUInt64LittleEndian(b.AsSpan(start + offset));
        if (q >> 62 != 3) return null;      // bits "suportado" e "válido"
        return (long)(q & (1UL << size * 8) - 1);
    }

    /// <summary>Nome dos atributos de uso comum; os demais aparecem só pelo número.</summary>
    public static string AttributeName(byte id) => id switch
    {
        1 => L.T("Erros de leitura"),
        5 => L.T("Setores realocados"),
        9 => L.T("Horas ligado"),
        10 => L.T("Tentativas de giro"),
        12 => L.T("Ciclos de energia"),
        187 => L.T("Erros não corrigidos"),
        190 or 194 => L.T("Temperatura"),
        196 => L.T("Eventos de realocação"),
        197 => L.T("Setores pendentes"),
        198 => L.T("Setores ilegíveis"),
        199 => L.T("Erros de comunicação (cabo)"),
        _ => L.T("Específico do fabricante")
    };

    // ---------------------------------------------------------------- PowerShell

    /// <summary>JSON do script de DiskHealthService. A saída pode vir com avisos em volta.</summary>
    public static IReadOnlyList<WindowsDiskInfo> ParseWindowsDisks(string output)
    {
        int start = output.IndexOf('['), end = output.LastIndexOf(']');
        if (start < 0 || end <= start) return [];
        try
        {
            using var doc = JsonDocument.Parse(output[start..(end + 1)]);
            var list = new List<WindowsDiskInfo>();
            foreach (var e in doc.RootElement.EnumerateArray())
            {
                if (e.ValueKind != JsonValueKind.Object || Num(e, "n") is not { } n) continue;
                var op = e.TryGetProperty("op", out var o) && o.ValueKind == JsonValueKind.Array
                    ? o.EnumerateArray().Where(x => x.ValueKind == JsonValueKind.Number).Select(x => x.GetInt32()).ToList() : [];
                list.Add(new WindowsDiskInfo((int)n, Str(e, "model"), Str(e, "fw"), (int?)Num(e, "health"), op,
                    (int?)Num(e, "wear"), Num(e, "temp") is { } t ? Celsius((int)t) : null, (int?)Num(e, "hours"), Num(e, "uncorrected")));
            }
            return list;
        }
        catch (JsonException) { return []; }

        static long? Num(JsonElement e, string name) => e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.Number && v.TryGetInt64(out var n) ? n : null;
        static string Str(JsonElement e, string name) => e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? (v.GetString() ?? "").Trim() : "";
    }

    private static int I32(byte[] b, int offset) => BinaryPrimitives.ReadInt32LittleEndian(b.AsSpan(offset));
}

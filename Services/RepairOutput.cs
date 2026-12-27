using System.Globalization;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;

namespace LiberaEspaco.Services;

/// <summary>
/// Texto das ferramentas do Windows, que não combinam entre si na codificação da saída redirecionada: sfc usa UTF-16LE,
/// netsh UTF-8, chkdsk a página ANSI e as demais (DISM, defrag, ipconfig) a OEM. A escolha é feita pelos próprios bytes, linha a linha.
/// Recebe pedaços de bytes e devolve texto, sem quebrar caracteres no meio.
/// </summary>
public sealed class RepairOutputDecoder
{
    private static readonly Encoding StrictUtf8 = new UTF8Encoding(false, throwOnInvalidBytes: true);
    private readonly Encoding _oem, _ansi;
    private readonly List<byte> _pending = [];
    private bool? _utf16;
    private bool _preferAnsi;

    public RepairOutputDecoder(Encoding? oem = null, Encoding? ansi = null)
    {
        _oem = oem ?? CodePage(GetOEMCP());
        _ansi = ansi ?? CodePage(GetACP());
    }

    public string Push(ReadOnlySpan<byte> bytes)
    {
        foreach (var b in bytes) _pending.Add(b);
        if (_utf16 is null)
        {
            if (_pending.Count < 2) return "";
            _utf16 = (_pending[0] == 0xFF && _pending[1] == 0xFE) || (_pending[0] != 0 && _pending[1] == 0);
        }
        // UTF-16: só pares completos; demais: só até a última quebra de linha
        var take = _utf16.Value ? _pending.Count & ~1 : Math.Max(_pending.LastIndexOf(0x0A), _pending.LastIndexOf(0x0D)) + 1;
        return Take(take);
    }

    /// <summary>Entrega o que sobrou no fim da saída.</summary>
    public string Flush() => Take(_utf16 == true ? _pending.Count & ~1 : _pending.Count);

    private string Take(int count)
    {
        if (count <= 0) return "";
        var data = _pending.GetRange(0, count).ToArray();
        _pending.RemoveRange(0, count);
        if (_utf16 == true) return Encoding.Unicode.GetString(data).TrimStart('\uFEFF');
        var sb = new StringBuilder();
        for (int start = 0, i = 0; i < data.Length; i++)
        {
            if (data[i] is not (0x0A or 0x0D) && i != data.Length - 1) continue;
            sb.Append(DecodeLine(data[start..(i + 1)]));
            start = i + 1;
        }
        return sb.ToString();
    }

    private string DecodeLine(byte[] line)
    {
        if (Array.TrueForAll(line, b => b < 0x80)) return Encoding.ASCII.GetString(line);
        try { return StrictUtf8.GetString(line); } catch (DecoderFallbackException) { }
        string oem = _oem.GetString(line), ansi = _ansi.GetString(line);
        int badOem = Oddities(oem), badAnsi = Oddities(ansi);
        // na página errada, letras acentuadas viram símbolos; em empate vale a escolha anterior
        if (badOem != badAnsi) _preferAnsi = badAnsi < badOem;
        return _preferAnsi ? ansi : oem;
    }

    private static int Oddities(string s) => s.Count(c => c >= 0x80 && !char.IsLetter(c) && c != '\u00A0');

    private static Encoding CodePage(uint cp)
    {
        try { return CodePagesEncodingProvider.Instance.GetEncoding((int)cp) ?? Encoding.GetEncoding((int)cp); }
        catch { return Encoding.Latin1; }
    }

    [DllImport("kernel32.dll")] private static extern uint GetOEMCP();
    [DllImport("kernel32.dll")] private static extern uint GetACP();
}

/// <summary>
/// Linhas da saída como um console mostraria: um CR sozinho reescreve a linha atual, então o progresso ocupa uma linha só.
/// Pode ser escrito e lido por threads diferentes.
/// </summary>
public sealed partial class RepairOutputBuffer
{
    private const int MaxLines = 5000;
    private readonly object _gate = new();
    private readonly List<string> _lines = [];
    private readonly StringBuilder _current = new();
    private bool _pendingCr;

    /// <summary>Última porcentagem vista (0 a 100) ou -1.</summary>
    public double Percent { get; private set; } = -1;
    public int Version { get; private set; }

    public void Append(string text)
    {
        lock (_gate)
        {
            foreach (var c in text)
            {
                if (c == '\r') { _pendingCr = true; NotePercent(); continue; }
                if (c == '\n') { Commit(); continue; }
                if (_pendingCr) { _current.Clear(); _pendingCr = false; }
                if (c >= ' ' || c == '\t') _current.Append(c);
            }
            NotePercent();
            Version++;
        }
    }

    public void AppendLine(string line) { lock (_gate) { if (_current.Length > 0) Commit(); } Append(line + "\n"); }

    public void ResetPercent() { lock (_gate) Percent = -1; }

    private void Commit()
    {
        _pendingCr = false;
        NotePercent();
        var line = _current.ToString().TrimEnd();
        _current.Clear();
        // progresso repetido em linhas separadas também fica só com a mais recente
        if (_lines.Count > 0 && ParsePercent(line) >= 0 && ParsePercent(_lines[^1]) >= 0 && Shape(line) == Shape(_lines[^1])) { _lines[^1] = line; return; }
        if (line.Length == 0 && (_lines.Count == 0 || _lines[^1].Length == 0)) return;
        _lines.Add(line);
        if (_lines.Count > MaxLines) _lines.RemoveRange(0, _lines.Count - MaxLines);
    }

    private void NotePercent()
    {
        var p = ParsePercent(_current.ToString());
        if (p >= 0) Percent = p;
    }

    /// <summary>A linha sem números nem desenho da barra, para saber se duas linhas são o mesmo progresso.</summary>
    private static string Shape(string line) => ShapeRegex().Replace(line, "");

    /// <summary>Última porcentagem da linha (no chkdsk é o total; as anteriores são da etapa), ou -1.</summary>
    public static double ParsePercent(string line)
    {
        var m = PercentRegex().Match(line);
        return m.Success && double.TryParse(m.Groups[1].Value.Replace(',', '.'), NumberStyles.Float, CultureInfo.InvariantCulture, out var p) && p <= 100 ? p : -1;
    }

    public string Text(int maxLines = int.MaxValue)
    {
        lock (_gate)
        {
            IEnumerable<string> lines = _lines.Count > maxLines ? _lines.Skip(_lines.Count - maxLines) : _lines;
            if (_current.Length > 0) lines = lines.Append(_current.ToString().TrimEnd());
            return string.Join(Environment.NewLine, lines);
        }
    }

    [GeneratedRegex(@"(?<![\d.,])(\d{1,3}(?:[.,]\d+)?)\s?%", RegexOptions.RightToLeft)] private static partial Regex PercentRegex();
    [GeneratedRegex(@"[\d.,:=\s]+")] private static partial Regex ShapeRegex();
}

/// <summary>O que o sfc registrou no CBS.log. As linhas [SR] são sempre em inglês, ao contrário da saída do comando.</summary>
public sealed record SfcLogSummary(bool Verified, bool Repaired, bool CannotRepair)
{
    public static SfcLogSummary Parse(IEnumerable<string> lines, DateTime since)
    {
        bool verified = false, repaired = false, cannot = false;
        // o log tem precisão de segundos
        since = since.AddSeconds(-1);
        foreach (var line in lines)
        {
            var at = line.IndexOf("[SR] ", StringComparison.Ordinal);
            if (at < 19 || !DateTime.TryParseExact(line[..19], "yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture, DateTimeStyles.None, out var when) || when < since) continue;
            var text = line[(at + 5)..].Trim();
            if (text.StartsWith("Verify complete", StringComparison.OrdinalIgnoreCase)) verified = true;
            else if (text.StartsWith("Cannot repair", StringComparison.OrdinalIgnoreCase)) cannot = true;
            else if (text.StartsWith("Repairing ", StringComparison.OrdinalIgnoreCase) && !text.StartsWith("Repairing 0 ", StringComparison.OrdinalIgnoreCase)
                     || text.StartsWith("Repaired ", StringComparison.OrdinalIgnoreCase)) repaired = true;
        }
        return new SfcLogSummary(verified, repaired, cannot);
    }

    /// <summary>Lê o CBS.log, que o Windows mantém aberto. offset: tamanho antes do sfc (se o log foi trocado, lê do começo).</summary>
    public static SfcLogSummary Read(string path, long offset, DateTime since)
    {
        using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        if (offset > 0 && offset <= fs.Length) fs.Seek(offset, SeekOrigin.Begin);
        using var reader = new StreamReader(fs, Encoding.UTF8);
        return Parse(Lines(reader), since);
    }

    private static IEnumerable<string> Lines(StreamReader r)
    {
        while (r.ReadLine() is { } line) yield return line;
    }
}

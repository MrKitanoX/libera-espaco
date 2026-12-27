using System.Diagnostics;
using System.Text;
using LiberaEspaco.Infrastructure;

namespace LiberaEspaco.Services;

public sealed class UpdateItem : ObservableObject
{
    public string Name { get; init; } = "";
    public string Id { get; init; } = "";
    public string Version { get; init; } = "";
    public string Available { get; init; } = "";
    /// <summary>O winget só atualiza este pacote quando ele é pedido pelo nome (pacote fixado).</summary>
    public bool ExplicitOnly { get; init; }

    private bool _isSelected = true;
    public bool IsSelected { get => _isSelected; set => Set(ref _isSelected, value); }

    private string _status = "";
    public string Status { get => _status; set => Set(ref _status, value); }

    private bool _failed;
    public bool Failed { get => _failed; set => Set(ref _failed, value); }

    private bool _done;
    public bool Done { get => _done; set => Set(ref _done, value); }

    private bool _isRunning;
    public bool IsRunning { get => _isRunning; set => Set(ref _isRunning, value); }

    public string VersionText => (Version.Length > 0 ? Version : "?") + "  →  " + Available;
}

public sealed class UpdatesListResult
{
    public List<UpdateItem> Items { get; } = [];
    public bool WingetMissing { get; set; }
    public bool NeedsAgreement { get; set; }
    public string Error { get; set; } = "";
}

/// <summary>Atualizações pelo winget (Gerenciador de Pacotes do Windows), apenas da fonte "winget".</summary>
public static class UpdatesService
{
    private static (int Code, string Output) RunWinget(string args, int timeoutMs, Action<string>? onLine = null, CancellationToken ct = default)
    {
        var psi = new ProcessStartInfo(ProcessUtil.SystemTool("winget.exe"), args)
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8
        };
        Process? p;
        try { p = Process.Start(psi); }
        catch (System.ComponentModel.Win32Exception) { return (-404, ""); }
        if (p is null) return (-1, "");
        using (p)
        {
            var sb = new StringBuilder();
            p.OutputDataReceived += (_, e) => { if (e.Data is null) return; lock (sb) sb.AppendLine(e.Data); onLine?.Invoke(e.Data); };
            p.ErrorDataReceived += (_, e) => { if (e.Data is null) return; lock (sb) sb.AppendLine(e.Data); };
            p.BeginOutputReadLine();
            p.BeginErrorReadLine();
            var deadline = DateTime.UtcNow.AddMilliseconds(timeoutMs);
            while (!p.WaitForExit(300))
            {
                if (ct.IsCancellationRequested || DateTime.UtcNow > deadline)
                {
                    try { p.Kill(true); } catch { }
                    if (ct.IsCancellationRequested) ct.ThrowIfCancellationRequested();
                    return (-2, sb.ToString());
                }
            }
            p.WaitForExit();
            lock (sb) return (p.ExitCode, sb.ToString());
        }
    }

    public static Task<UpdatesListResult> ListAsync(bool includeUnknown, bool acceptSourceAgreements, CancellationToken ct) => Task.Run(() =>
    {
        var result = new UpdatesListResult();
        var args = "upgrade --source winget --disable-interactivity" + (includeUnknown ? " --include-unknown" : "") + (acceptSourceAgreements ? " --accept-source-agreements" : "");
        var (code, output) = RunWinget(args, 180000, ct: ct);
        if (code == -404) { result.WingetMissing = true; return result; }
        if (output.Contains("agreement", StringComparison.OrdinalIgnoreCase) && output.Contains("--accept-source-agreements", StringComparison.OrdinalIgnoreCase)
            && !output.Contains("----"))
        {
            result.NeedsAgreement = true;
            return result;
        }
        result.Items.AddRange(ParseTables(output));
        if (result.Items.Count == 0 && code != 0 && !output.Contains("----"))
        {
            // 0x8A15002B = nenhuma atualização disponível em algumas versões
            if (code != unchecked((int)0x8A15002B))
                result.Error = LastMeaningfulLine(output) ?? L.T("winget retornou o código ") + code;
        }
        return result;
    }, ct);

    /// <summary>Lê as tabelas do "winget upgrade" pelas posições das colunas do cabeçalho (funciona em qualquer idioma).</summary>
    public static List<UpdateItem> ParseTables(string output)
    {
        var items = new List<UpdateItem>();
        var lines = output.Replace("\r", "").Split('\n').Select(l => l.TrimStart('﻿')).ToList();
        var explicitSection = false;
        for (var i = 1; i < lines.Count; i++)
        {
            if (!IsDashLine(lines[i])) continue;
            var header = lines[i - 1];
            // texto antes do cabeçalho de uma segunda tabela indica pacotes fixados ("require explicit targeting")
            if (i >= 2 && items.Count > 0) explicitSection = true;
            var starts = ColumnStarts(header);
            if (starts.Count < 4) continue;
            for (var j = i + 1; j < lines.Count; j++)
            {
                var row = lines[j];
                if (row.Trim().Length == 0 || IsDashLine(row)) break;
                if (row.Length < starts[3]) break; // linhas de rodapé (L.T("7 upgrades available."))
                string Col(int c)
                {
                    var s = starts[c];
                    var e = c + 1 < starts.Count ? starts[c + 1] : row.Length;
                    if (s >= row.Length) return "";
                    return row[s..Math.Min(e, row.Length)].Trim();
                }
                var name = Col(0);
                var id = Col(1);
                var ver = Col(2);
                var avail = Col(3);
                if (id.Length == 0 || id.Contains(' ') || avail.Length == 0) continue;
                items.Add(new UpdateItem { Name = name, Id = id, Version = ver, Available = avail, ExplicitOnly = explicitSection, IsSelected = !explicitSection });
            }
        }
        return items;
    }

    private static bool IsDashLine(string l) => l.Length >= 10 && l.Trim().All(c => c == '-');

    private static List<int> ColumnStarts(string header)
    {
        // uma coluna começa onde há texto depois de pelo menos dois espaços; títulos com espaço simples
        // ("Versão disponível") continuam na mesma coluna
        var starts = new List<int>();
        for (var i = 0; i < header.Length; i++)
        {
            if (header[i] == ' ') continue;
            if (i == 0 || (i >= 2 && header[i - 1] == ' ' && header[i - 2] == ' ')) starts.Add(i);
        }
        return starts;
    }

    private static string? LastMeaningfulLine(string output)
        => output.Replace("\r", "").Split('\n').Select(l => l.Trim())
            .LastOrDefault(l => l.Length > 3 && !l.All(c => c is '-' or '\\' or '|' or '/' or ' ' or '█' or '▒'));

    /// <summary>Atualiza um pacote em modo silencioso. Retorna (ok, mensagem).</summary>
    public static Task<(bool Ok, string Message)> UpgradeAsync(UpdateItem item, Action<string>? onProgress, CancellationToken ct) => Task.Run(() =>
    {
        var args = "upgrade --id \"" + item.Id + "\" --exact --source winget --silent --disable-interactivity --accept-package-agreements --accept-source-agreements";
        var (code, output) = RunWinget(args, 60 * 60 * 1000, line =>
        {
            var t = line.Trim();
            if (t.Length > 3 && !t.All(c => c is '-' or '\\' or '|' or '/' or ' ')) onProgress?.Invoke(t.Length > 90 ? t[..90] + "…" : t);
        }, ct);
        var last = LastMeaningfulLine(output) ?? "";
        return code switch
        {
            0 => (true, L.T("Atualizado para ") + item.Available),
            unchecked((int)0x8A150109) or 3010 or 1641 => (true, L.T("Atualizado; o Windows pede reinicialização")),
            unchecked((int)0x8A15002B) => (false, L.T("o winget não encontrou atualização aplicável")),
            unchecked((int)0x8A150056) => (false, L.T("o programa está aberto: feche-o e tente de novo")),
            -2 => (false, L.T("tempo esgotado")),
            _ => (false, last.Length > 0 ? last : L.T("winget retornou o código 0x") + code.ToString("X8"))
        };
    }, ct);
}

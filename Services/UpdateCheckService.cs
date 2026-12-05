using System.Diagnostics;
using System.Net.Http;
using System.Reflection;
using System.Security.Cryptography;
using System.Text.Json;

namespace LiberaEspaco.Services;

public sealed record ReleaseInfo(Version Version, string Tag, string Name, string Notes, string PageUrl, string? SetupUrl, long SetupSize, string? SumsUrl);

/// <summary>
/// Aviso de nova versão do próprio LiberaEspaço: consulta a última release no GitHub (só isso, sem enviar dados do usuário)
/// e, na versão instalada, baixa o instalador novo, confere o SHA-256 publicado na release e o executa.
/// </summary>
public static class UpdateCheckService
{
    public const string Repo = "MrKitanoX/libera-espaco";
    private const string LatestApi = "https://api.github.com/repos/" + Repo + "/releases/latest";

    /// <summary>Para testes: finge estar numa versão (argumento --fake-version).</summary>
    public static string? FakeCurrentVersion { get; set; }

    public static Version CurrentVersion
    {
        get
        {
            if (FakeCurrentVersion is not null && ParseVersion(FakeCurrentVersion) is { } fake) return fake;
            var asm = Assembly.GetExecutingAssembly();
            var info = asm.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion;
            return (info is not null ? ParseVersion(info) : null) ?? asm.GetName().Version ?? new Version(0, 0);
        }
    }

    /// <summary>"v1.3.0", "1.3.0-beta+abc" → 1.3.0.</summary>
    public static Version? ParseVersion(string text)
    {
        var t = text.Trim().TrimStart('v', 'V');
        var cut = t.IndexOfAny(['-', '+', ' ']);
        if (cut >= 0) t = t[..cut];
        if (!Version.TryParse(t, out var v)) return null;
        // normaliza 1.3 → 1.3.0 para comparar com 1.3.0
        return new Version(v.Major, v.Minor, Math.Max(0, v.Build));
    }

    public static bool IsNewer(Version latest, Version current) =>
        new Version(latest.Major, latest.Minor, Math.Max(0, latest.Build)) > new Version(current.Major, current.Minor, Math.Max(0, current.Build));

    /// <summary>Instalado pelo setup (tem o desinstalador do Inno ao lado do exe) e não é a versão portable.</summary>
    public static bool IsInstalledCopy => !Log.IsPortable && File.Exists(Path.Combine(AppContext.BaseDirectory, "unins000.exe"));

    private static HttpClient NewClient()
    {
        var http = new HttpClient { Timeout = TimeSpan.FromSeconds(20) };
        // identificação genérica do cliente; nenhum dado do usuário vai na requisição
        http.DefaultRequestHeaders.UserAgent.ParseAdd("LiberaEspaco-UpdateCheck/" + CurrentVersion);
        http.DefaultRequestHeaders.Accept.ParseAdd("application/vnd.github+json");
        return http;
    }

    public static async Task<(ReleaseInfo? Release, string? Error)> GetLatestAsync(CancellationToken ct)
    {
        try
        {
            using var http = NewClient();
            using var resp = await http.GetAsync(LatestApi, ct);
            if (!resp.IsSuccessStatusCode) return (null, "GitHub respondeu " + (int)resp.StatusCode + ".");
            await using var s = await resp.Content.ReadAsStreamAsync(ct);
            using var doc = await JsonDocument.ParseAsync(s, cancellationToken: ct);
            return (Parse(doc.RootElement), null);
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested) { return (null, "Tempo esgotado ao consultar o GitHub."); }
        catch (HttpRequestException ex) { return (null, L.T("Sem conexão com o GitHub: ") + ex.Message); }
        catch (Exception ex) { return (null, ex.Message); }
    }

    /// <summary>Lê o JSON de uma release do GitHub (separado para os testes).</summary>
    public static ReleaseInfo? Parse(JsonElement root)
    {
        var tag = root.TryGetProperty("tag_name", out var t) ? t.GetString() ?? "" : "";
        var version = ParseVersion(tag);
        if (version is null) return null;
        if (root.TryGetProperty("draft", out var d) && d.ValueKind == JsonValueKind.True) return null;
        if (root.TryGetProperty("prerelease", out var p) && p.ValueKind == JsonValueKind.True) return null;

        string? setupUrl = null, sumsUrl = null;
        long setupSize = 0;
        if (root.TryGetProperty("assets", out var assets) && assets.ValueKind == JsonValueKind.Array)
        {
            foreach (var a in assets.EnumerateArray())
            {
                var name = a.TryGetProperty("name", out var n) ? n.GetString() ?? "" : "";
                var url = a.TryGetProperty("browser_download_url", out var u) ? u.GetString() : null;
                if (url is null) continue;
                if (name.StartsWith("LiberaEspaco-Setup-", StringComparison.OrdinalIgnoreCase) && name.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
                {
                    setupUrl = url;
                    setupSize = a.TryGetProperty("size", out var sz) && sz.TryGetInt64(out var l) ? l : 0;
                }
                else if (name.Equals("SHA256SUMS.txt", StringComparison.OrdinalIgnoreCase)) sumsUrl = url;
            }
        }
        return new ReleaseInfo(version, tag,
            root.TryGetProperty("name", out var nm) ? nm.GetString() ?? tag : tag,
            root.TryGetProperty("body", out var b) ? b.GetString() ?? "" : "",
            root.TryGetProperty("html_url", out var h) ? h.GetString() ?? "" : "https://github.com/" + Repo + "/releases/latest",
            setupUrl, setupSize, sumsUrl);
    }

    /// <summary>Procura nova versão respeitando a configuração e a versão que o usuário pediu para pular.</summary>
    public static async Task<ReleaseInfo?> CheckOnStartupAsync(CancellationToken ct)
    {
        var s = SettingsService.Current;
        if (!s.CheckForUpdates) return null;
        var (release, error) = await GetLatestAsync(ct);
        s.LastUpdateCheck = DateTime.Now;
        SettingsService.Save();
        if (release is null) { Log.Info("Verificação de nova versão: " + (error ?? "sem release")); return null; }
        if (!IsNewer(release.Version, CurrentVersion)) return null;
        if (s.SkippedVersion == release.Version.ToString()) return null;
        Log.Info("Nova versão disponível: " + release.Version + " (atual " + CurrentVersion + ").");
        return release;
    }

    /// <summary>Baixa o instalador para %TEMP%, confere o SHA-256 da release (quando publicado) e devolve o caminho.</summary>
    public static async Task<string> DownloadSetupAsync(ReleaseInfo r, IProgress<double>? progress, CancellationToken ct)
    {
        if (r.SetupUrl is null) throw new InvalidOperationException(L.T("A release não tem instalador."));
        var file = Path.Combine(Path.GetTempPath(), "LiberaEspaco-Setup-" + r.Version + ".exe");
        using var http = NewClient();
        http.Timeout = TimeSpan.FromMinutes(10);
        using (var resp = await http.GetAsync(r.SetupUrl, HttpCompletionOption.ResponseHeadersRead, ct))
        {
            resp.EnsureSuccessStatusCode();
            var total = resp.Content.Headers.ContentLength ?? r.SetupSize;
            await using var src = await resp.Content.ReadAsStreamAsync(ct);
            await using var dst = File.Create(file);
            var buf = new byte[81920];
            long done = 0;
            int n;
            while ((n = await src.ReadAsync(buf, ct)) > 0)
            {
                await dst.WriteAsync(buf.AsMemory(0, n), ct);
                done += n;
                if (total > 0) progress?.Report(done * 100.0 / total);
            }
        }

        if (r.SumsUrl is not null)
        {
            var sums = await http.GetStringAsync(r.SumsUrl, ct);
            var expected = ExpectedHash(sums, Path.GetFileName(new Uri(r.SetupUrl).LocalPath));
            if (expected is null) throw new InvalidOperationException(L.T("O SHA256SUMS.txt da release não lista o instalador."));
            string actual;
            await using (var fs = File.OpenRead(file)) actual = Convert.ToHexString(await SHA256.HashDataAsync(fs, ct));
            if (!actual.Equals(expected, StringComparison.OrdinalIgnoreCase))
            {
                File.Delete(file);
                throw new InvalidOperationException(L.T("O instalador baixado não confere com o SHA-256 publicado. Nada foi executado."));
            }
        }
        return file;
    }

    /// <summary>Linha "hash  nome" (formato do sha256sum e do build-release.ps1).</summary>
    public static string? ExpectedHash(string sums, string fileName)
    {
        foreach (var raw in sums.Split('\n'))
        {
            var line = raw.Trim();
            var sp = line.IndexOfAny([' ', '\t']);
            if (sp <= 0) continue;
            var hash = line[..sp];
            var name = line[sp..].Trim().TrimStart('*');
            if (name.Equals(fileName, StringComparison.OrdinalIgnoreCase) && hash.Length == 64) return hash;
        }
        return null;
    }

    public static void RunSetup(string file)
    {
        // /SP- pula a pergunta inicial; o assistente do Inno fecha o LiberaEspaço aberto (CloseApplications) e oferece abrir de novo no fim
        Process.Start(new ProcessStartInfo(file, "/SP-") { UseShellExecute = true });
    }
}

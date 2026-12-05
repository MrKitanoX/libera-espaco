using System.Text;

namespace LiberaEspaco.Services;

/// <summary>
/// Comandos de diagnóstico sem interface, para testar os módulos isoladamente:
///   LiberaEspaco.exe --diag &lt;módulo&gt; [argumentos] --out resultado.txt
/// </summary>
public static class Diagnostics
{
    public static async Task<string> RunAsync(string module, string[] args)
    {
        var sb = new StringBuilder();
        try
        {
            switch (module.ToLowerInvariant())
            {
                case "guard":
                {
                    // --diag guard "<chave de desinstalação>" "<nome do programa que está sendo removido>"
                    var key = Arg(args, 0);
                    var app = Arg(args, 1);
                    var other = RemovalService.OtherProgramGuard(key, app);
                    sb.AppendLine(other is null ? "PERMITIDO: " + key : "BLOQUEADO (pertence a \"" + other + "\"): " + key);
                    break;
                }
                case "backups":
                {
                    foreach (var s in BackupService.LoadSessions())
                    {
                        sb.AppendLine(s.DateText + " | " + s.App + " | " + s.Summary + (s.IsLegacy ? " | (versão 1.0)" : ""));
                        foreach (var i in s.Items.Take(40))
                            sb.AppendLine("   [" + i.KindText + "] " + i.Title + (i.Hint.Length > 0 ? "  ! " + i.Hint : ""));
                    }
                    break;
                }
                case "notify":
                {
                    // --diag notify "título" "texto"
                    await Native.TrayNotification.ShowAsync(Arg(args, 0).Length > 0 ? Arg(args, 0) : "LiberaEspaço", Arg(args, 1).Length > 0 ? Arg(args, 1) : "Teste de notificação.", 6);
                    sb.AppendLine("Notificação enviada.");
                    break;
                }
                case "update-check":
                {
                    // --diag update-check [versão atual fingida]
                    if (Arg(args, 0).Length > 0) UpdateCheckService.FakeCurrentVersion = Arg(args, 0);
                    var (r, error) = await UpdateCheckService.GetLatestAsync(CancellationToken.None);
                    sb.AppendLine("Versão atual: " + UpdateCheckService.CurrentVersion + " | instalada pelo setup: " + UpdateCheckService.IsInstalledCopy);
                    if (r is null) { sb.AppendLine("Erro: " + error); break; }
                    sb.AppendLine("Última release: " + r.Version + " (" + r.Tag + ") " + r.Name);
                    sb.AppendLine("Mais nova que a atual: " + UpdateCheckService.IsNewer(r.Version, UpdateCheckService.CurrentVersion));
                    sb.AppendLine("Página: " + r.PageUrl);
                    sb.AppendLine("Setup: " + (r.SetupUrl ?? "(nenhum)") + " | " + r.SetupSize + " bytes");
                    sb.AppendLine("SHA256SUMS: " + (r.SumsUrl ?? "(nenhum)"));
                    break;
                }
                case "update-download":
                {
                    // baixa e confere o setup da última release (não executa)
                    var (r, error) = await UpdateCheckService.GetLatestAsync(CancellationToken.None);
                    if (r is null) { sb.AppendLine("Erro: " + error); break; }
                    var file = await UpdateCheckService.DownloadSetupAsync(r, null, CancellationToken.None);
                    sb.AppendLine("Baixado e conferido: " + file + " (" + new FileInfo(file).Length + " bytes)");
                    break;
                }
                case "exclusions":
                {
                    // --diag exclusions <caminho>…: diz se cada caminho está coberto por uma exceção
                    foreach (var e in ExclusionService.List()) sb.AppendLine("Exceção: " + e.Path + " (" + e.Source + ")");
                    foreach (var a in args) sb.AppendLine((ExclusionService.IsExcluded(a) ? "EXCLUÍDO: " : "sugerível: ") + a);
                    break;
                }
                default:
                    await DiagnosticsExtra.RunAsync(module, args, sb);
                    break;
            }
        }
        catch (Exception ex) { sb.AppendLine("ERRO: " + ex); }
        return sb.ToString();
    }

    public static string Arg(string[] args, int i) => i < args.Length ? args[i] : "";
}

/// <summary>Diagnósticos dos módulos novos (preenchido conforme os módulos são adicionados).</summary>
public static partial class DiagnosticsExtra
{
    public static Task RunAsync(string module, string[] args, StringBuilder sb)
    {
        if (!TryRun(module, args, sb, out var task)) sb.AppendLine("Módulo de diagnóstico desconhecido: " + module);
        return task ?? Task.CompletedTask;
    }

    static partial void Dispatch(string module, string[] args, StringBuilder sb, ref Task? task, ref bool handled);

    private static bool TryRun(string module, string[] args, StringBuilder sb, out Task? task)
    {
        task = null;
        var handled = false;
        Dispatch(module, args, sb, ref task, ref handled);
        return handled;
    }
}

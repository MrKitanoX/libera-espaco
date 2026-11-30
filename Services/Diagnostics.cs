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

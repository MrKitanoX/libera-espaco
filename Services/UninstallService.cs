using System.Diagnostics;
using System.Text.RegularExpressions;
using LiberaEspaco.Models;

namespace LiberaEspaco.Services;

public enum UninstallResult
{
    /// <summary>O programa saiu (ou sai na próxima reinicialização).</summary>
    Removed,
    /// <summary>O desinstalador rodou, mas o programa continua instalado.</summary>
    StillInstalled,
    /// <summary>Cancelado no próprio desinstalador (código 1602).</summary>
    Cancelled,
    /// <summary>O desinstalador não existe ou não pôde ser iniciado.</summary>
    NotStarted,
    /// <summary>O usuário cancelou no LiberaEspaço enquanto o desinstalador rodava.</summary>
    Interrupted
}

public sealed record UninstallOutcome(UninstallResult Result, int ExitCode, string Message, bool RebootRequired = false)
{
    public bool Started => Result != UninstallResult.NotStarted;
}

public static class UninstallService
{
    /// <summary>
    /// Decide se o programa saiu mesmo. O código de saída sozinho não basta: desinstaladores NSIS/Inno devolvem 0 pelo
    /// processo original mesmo quando o usuário desiste, e um MSI que falha (1603) deixa tudo instalado.
    /// </summary>
    internal static UninstallResult Classify(InstalledApp app, int exitCode, bool registered, Func<string, bool> fileExists)
    {
        if (app.Kind == AppKind.StoreApp) return exitCode == 0 ? UninstallResult.Removed : UninstallResult.StillInstalled;
        // 3010/1641: falta só reiniciar; 1605: o Windows Installer já não conhece o produto (a entrada é um resquício)
        if (!registered || exitCode is 3010 or 1641 or 1605) return UninstallResult.Removed;
        if (exitCode == 1602) return UninstallResult.Cancelled;
        // a entrada ficou, mas o desinstalador sumiu: o programa saiu e esqueceu a chave
        var (exe, _) = CommandLine.Split(Environment.ExpandEnvironmentVariables(app.UninstallString));
        return !app.IsWindowsInstaller && Path.IsPathRooted(exe) && !fileExists(exe) ? UninstallResult.Removed : UninstallResult.StillInstalled;
    }

    private static bool IsRegistered(InstalledApp app)
    {
        if (app.RegistryKey.Length == 0) return false;
        using var k = RegistryPath.Open(app.RegistryKey);
        return RegistryPath.ReadString(k, "DisplayName").Trim().Length > 0;
    }

    /// <summary>Classifica o resultado, dando alguns segundos para o desinstalador terminar de apagar a própria entrada.</summary>
    private static async Task<UninstallResult> VerifyAsync(InstalledApp app, int exitCode, CancellationToken ct)
    {
        var deadline = DateTime.UtcNow.AddSeconds(8);
        while (true)
        {
            var result = Classify(app, exitCode, IsRegistered(app), File.Exists);
            if (result != UninstallResult.StillInstalled || app.Kind == AppKind.StoreApp || DateTime.UtcNow >= deadline) return result;
            await Task.Delay(500, ct);
        }
    }

    public static (string Exe, string Args, string Description) BuildCommand(InstalledApp app, bool quiet)
    {
        if (app.Kind == AppKind.StoreApp)
        {
            return ("powershell.exe",
                "-NoProfile -NonInteractive -ExecutionPolicy Bypass -Command \"Remove-AppxPackage -Package '" + app.PackageFullName.Replace("'", "''") + "'\"",
                L.T("Remove-AppxPackage ") + app.PackageFullName);
        }

        var cmd = quiet && app.QuietUninstallString.Length > 0 ? app.QuietUninstallString : app.UninstallString;
        cmd = Environment.ExpandEnvironmentVariables(cmd);

        // Windows Installer
        if (cmd.Contains("msiexec", StringComparison.OrdinalIgnoreCase) || (app.IsWindowsInstaller && app.ProductCode.Length > 0))
        {
            var guid = app.ProductCode.Length > 0 ? app.ProductCode : InstalledAppsService.GuidRegex().Match(cmd).Value;
            if (guid.Length > 0)
            {
                var args = "/x " + guid + (quiet ? " /qn /norestart" : "");
                return ("msiexec.exe", args, "msiexec.exe " + args);
            }
        }

        var (exe, rest) = CommandLine.Split(cmd);
        if (quiet && app.QuietUninstallString.Length == 0)
        {
            var exeName = Path.GetFileNameWithoutExtension(exe);
            if (Regex.IsMatch(exeName, @"^unins\d+$", RegexOptions.IgnoreCase))            // Inno Setup
                rest = (rest + " /VERYSILENT /SUPPRESSMSGBOXES /NORESTART").Trim();
            else if (Regex.IsMatch(exeName, @"^(uninst(all)?|un_a|uninstaller)$", RegexOptions.IgnoreCase)) // NSIS
                rest = (rest + " /S").Trim();
        }
        return (exe, rest, (exe.Contains(' ') ? "\"" + exe + "\"" : exe) + (rest.Length > 0 ? " " + rest : ""));
    }

    public static async Task<UninstallOutcome> RunAsync(InstalledApp app, bool quiet, CancellationToken ct)
    {
        var (exe, args, description) = BuildCommand(app, quiet);
        if (exe.Length == 0)
            return new UninstallOutcome(UninstallResult.NotStarted, -1, L.T("Este programa não possui comando de desinstalação registrado."));

        if (Path.IsPathRooted(exe) && !File.Exists(exe))
            return new UninstallOutcome(UninstallResult.NotStarted, -1, L.T("O desinstalador não foi encontrado em:\n") + exe);

        Log.Info("Executando desinstalador: " + description);

        var psi = new ProcessStartInfo(ProcessUtil.SystemTool(exe), args) { UseShellExecute = true };
        if (app.Kind == AppKind.StoreApp) { psi.UseShellExecute = false; psi.CreateNoWindow = true; }
        var wd = Path.IsPathRooted(exe) ? Path.GetDirectoryName(exe) : null;
        if (wd is not null && Directory.Exists(wd)) psi.WorkingDirectory = wd;

        Process? process;
        try { process = Process.Start(psi); }
        catch (Exception ex)
        {
            Log.Error("Falha ao iniciar desinstalador", ex);
            return new UninstallOutcome(UninstallResult.NotStarted, -1, L.T("Não foi possível iniciar o desinstalador: ") + ex.Message);
        }
        if (process is null) return new UninstallOutcome(UninstallResult.NotStarted, -1, L.T("O desinstalador não iniciou."));

        int exitCode;
        UninstallResult result;
        try
        {
            using (process)
            {
                await process.WaitForExitAsync(ct);
                exitCode = SafeExitCode(process);
            }

            // Desinstaladores NSIS/Inno copiam-se para %TEMP% e o processo original encerra na hora.
            await WaitForDetachedUninstallersAsync(exe, ct);
            result = await VerifyAsync(app, exitCode, ct);
        }
        catch (OperationCanceledException)
        {
            // o desinstalador do fabricante pode continuar aberto: não dá para dizer que o programa saiu
            return new UninstallOutcome(UninstallResult.Interrupted, -1, L.T("Cancelado pelo usuário."));
        }

        var reboot = exitCode is 3010 or 1641;
        var msg = exitCode switch
        {
            0 when result == UninstallResult.StillInstalled => L.T("O desinstalador terminou, mas o programa continua instalado."),
            0 => L.T("Desinstalador concluído."),
            3010 or 1641 => L.T("Desinstalador concluído; o Windows pede reinicialização."),
            1602 => L.T("Desinstalação cancelada pelo usuário no desinstalador."),
            1605 => L.T("O Windows Installer informa que o produto já não está instalado."),
            _ => L.T("Desinstalador encerrou com código ") + exitCode + "."
        };
        Log.Info(msg);
        return new UninstallOutcome(result, exitCode, msg, reboot);
    }

    private static int SafeExitCode(Process p)
    {
        try { return p.ExitCode; } catch { return 0; }
    }

    private static async Task WaitForDetachedUninstallersAsync(string originalExe, CancellationToken ct)
    {
        var baseName = Path.GetFileNameWithoutExtension(originalExe);
        var deadline = DateTime.UtcNow.AddMinutes(15);
        await Task.Delay(1500, ct);
        while (DateTime.UtcNow < deadline && !ct.IsCancellationRequested)
        {
            var running = Process.GetProcesses();
            var busy = false;
            foreach (var p in running)
            {
                try
                {
                    var n = p.ProcessName;
                    if (n.StartsWith("Au_", StringComparison.OrdinalIgnoreCase)     // NSIS
                        || n.StartsWith("_iu", StringComparison.OrdinalIgnoreCase)  // Inno Setup
                        || n.StartsWith("Un_", StringComparison.OrdinalIgnoreCase)
                        || (baseName.Length > 0 && !baseName.Equals("msiexec", StringComparison.OrdinalIgnoreCase)
                            && !baseName.Equals("powershell", StringComparison.OrdinalIgnoreCase)
                            && n.Equals(baseName, StringComparison.OrdinalIgnoreCase)))
                    { busy = true; }
                }
                catch { }
                finally { p.Dispose(); }
                if (busy) break;
            }
            if (!busy) return;
            await Task.Delay(700, ct);
        }
    }

    /// <summary>Cria um ponto de restauração do sistema (pode levar alguns segundos).</summary>
    public static Task<(bool Ok, string Message)> CreateRestorePointAsync(string description) => Task.Run(() =>
    {
        var script = "Checkpoint-Computer -Description '" + description.Replace("'", "''") + "' -RestorePointType APPLICATION_UNINSTALL";
        var (code, output) = ProcessUtil.Run("powershell.exe",
            "-NoProfile -NonInteractive -ExecutionPolicy Bypass -Command \"" + script + "\"", 180000);
        if (code == 0 && !output.Contains("Checkpoint-Computer :", StringComparison.OrdinalIgnoreCase)
                      && !output.Contains("não pode", StringComparison.OrdinalIgnoreCase)
                      && !output.Contains("cannot", StringComparison.OrdinalIgnoreCase))
            return (true, L.T("Ponto de restauração criado."));
        var reason = output.Length > 0 ? output : L.T("código ") + code;
        if (reason.Contains("1440", StringComparison.Ordinal) || reason.Contains("24 horas", StringComparison.OrdinalIgnoreCase) || reason.Contains("24 hours", StringComparison.OrdinalIgnoreCase))
            reason = L.T("O Windows só permite um ponto de restauração a cada 24 horas por padrão. Já existe um ponto recente.");
        else if (reason.Contains("Restauração do Sistema", StringComparison.OrdinalIgnoreCase) || reason.Contains("System Restore", StringComparison.OrdinalIgnoreCase))
            reason = L.T("A Restauração do Sistema parece estar desativada para a unidade do sistema.");
        return (false, reason);
    });
}

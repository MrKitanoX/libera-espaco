using LiberaEspaco.Models;
using LiberaEspaco.Native;
using Microsoft.Win32;

namespace LiberaEspaco.Services;

public sealed class RemovalSummary
{
    public int Removed { get; set; }
    public int Scheduled { get; set; }
    public int Failed { get; set; }
    public int Recycled { get; set; }
    public long BytesFreed { get; set; }
    public string BackupFolder { get; set; } = "";
    public bool RebootRecommended => Scheduled > 0;
}

internal readonly record struct Outcome(bool Ok, bool Scheduled, string Error, bool Recycled = false)
{
    public static Outcome Done => new(true, false, "");
    public static Outcome Fail(string e) => new(false, false, e);
}

/// <summary>
/// Remove os resquícios selecionados. Tudo que é removido fica registrado no manifesto da sessão de backup:
/// chaves e serviços em .reg, tarefas em .xml, arquivos e pastas na Lixeira sempre que possível.
/// Com "force" finaliza processos, toma posse e agenda a exclusão na reinicialização.
/// </summary>
public static class RemovalService
{
    public static Task<RemovalSummary> RemoveAsync(IReadOnlyList<LeftoverItem> items, bool force, string appName,
        IProgress<string>? progress, CancellationToken ct)
        => Task.Run(() => Remove(items, force, appName, progress, ct), ct);

    private static RemovalSummary Remove(IReadOnlyList<LeftoverItem> items, bool force, string appName, IProgress<string>? progress, CancellationToken ct)
    {
        var summary = new RemovalSummary();
        var safeName = string.Concat(appName.Where(c => !Path.GetInvalidFileNameChars().Contains(c))).Trim();
        if (safeName.Length == 0) safeName = "programa";
        summary.BackupFolder = Path.Combine(Log.BackupDirectory, DateTime.Now.ToString("yyyyMMdd-HHmmss") + " " + safeName);
        var session = new BackupSession(summary.BackupFolder, appName);

        if (force) Privileges.EnableAllForRemoval();

        static int Order(LeftoverKind k) => k switch
        {
            LeftoverKind.Service => 0,
            LeftoverKind.ScheduledTask => 1,
            LeftoverKind.Shortcut => 2,
            LeftoverKind.File => 3,
            LeftoverKind.Folder => 4,
            LeftoverKind.PathEntry => 5,
            LeftoverKind.RegistryValue => 6,
            LeftoverKind.RegistryKey => 7,
            _ => 9
        };

        try
        {
            foreach (var item in items.OrderBy(i => Order(i.Kind)).ThenByDescending(i => i.Path.Length))
            {
                ct.ThrowIfCancellationRequested();
                progress?.Report(L.T("Removendo ") + item.KindText.ToLowerInvariant() + ": " + item.Display);
                try
                {
                    var outcome = item.Kind switch
                    {
                        LeftoverKind.Folder or LeftoverKind.File or LeftoverKind.Shortcut => DeletePath(item, force, session),
                        LeftoverKind.RegistryKey => DeleteRegistryKey(item, force, session, appName),
                        LeftoverKind.RegistryValue => DeleteRegistryValue(item, force, session),
                        LeftoverKind.Service => DeleteService(item, force, session),
                        LeftoverKind.ScheduledTask => DeleteTask(item, session),
                        LeftoverKind.PathEntry => RemovePathEntry(item, session),
                        _ => Outcome.Fail(L.T("tipo não suportado"))
                    };

                    if (outcome.Ok)
                    {
                        if (item.Kind == LeftoverKind.Folder && !outcome.Scheduled) MoveFolderService.Forget(item.Path);
                        item.Status = outcome.Scheduled ? L.T("Agendado para a reinicialização") : outcome.Recycled ? L.T("Movido para a Lixeira") : L.T("Removido");
                        item.Failed = false;
                        if (outcome.Scheduled) summary.Scheduled++;
                        else
                        {
                            summary.Removed++;
                            summary.BytesFreed += item.SizeBytes;
                            if (outcome.Recycled) summary.Recycled++;
                        }
                        Log.Info((outcome.Scheduled ? "Agendado: " : outcome.Recycled ? "Lixeira: " : "Removido: ") + item.KindText + " " + item.Display);
                    }
                    else
                    {
                        item.Status = L.T("Falhou: ") + outcome.Error;
                        item.Failed = true;
                        summary.Failed++;
                        Log.Warn("Falha ao remover " + item.KindText + " " + item.Display + ": " + outcome.Error);
                    }
                }
                catch (OperationCanceledException) { throw; }
                catch (Exception ex)
                {
                    item.Status = L.T("Falhou: ") + ex.Message;
                    item.Failed = true;
                    summary.Failed++;
                    Log.Error("Erro ao remover " + item.Display, ex);
                }
            }
        }
        finally
        {
            // mesmo cancelada, a sessão precisa registrar o que já foi removido
            session.Save();
        }

        if (items.Any(i => i.Kind == LeftoverKind.PathEntry && !i.Failed))
            BroadcastEnvironmentChange();

        return summary;
    }

    // ------------------------------------------------------------------------------------------------ files

    private static Outcome DeletePath(LeftoverItem item, bool force, BackupSession session)
    {
        var path = item.Path;
        if (!Directory.Exists(path) && !File.Exists(path)) return Outcome.Done;

        // atalho de uma pasta movida: sai só ele, os arquivos do outro disco têm o próprio item
        if (MoveFolderService.TargetOfLink(path) is not null) { Directory.Delete(path, false); return Outcome.Done; }

        if (force) ProcessUtil.KillProcessesUnder(path);

        // 1) Lixeira: dá para desfazer pela página Backups ou pela própria Lixeira
        if (RecycleBin.Send(path, out var recycleError))
        {
            session.Add(BackupKinds.Recycled, path);
            return new Outcome(true, false, "", Recycled: true);
        }
        Log.Info("Lixeira indisponível para " + path + " (" + recycleError + "); tentando excluir diretamente.");

        // 2) exclusão direta (itens grandes demais para a Lixeira, unidades sem Lixeira)
        if (TryDelete(path, out var err)) { session.Add(BackupKinds.Deleted, path); return Outcome.Done; }
        if (!force) return Outcome.Fail(err);

        // 3) modo forçado: finaliza processos, toma posse, tenta de novo, senão agenda para o boot
        ProcessUtil.KillProcessesUnder(path);
        Thread.Sleep(400);
        TakeOwnershipFs(path);
        if (TryDelete(path, out err)) { session.Add(BackupKinds.Deleted, path); return Outcome.Done; }

        if (ScheduleDeleteOnReboot(path))
        {
            session.Add(BackupKinds.Deleted, path, label: path + L.T(" (na reinicialização)"));
            return new Outcome(true, true, "");
        }
        return Outcome.Fail(err);
    }

    private static bool TryDelete(string path, out string error)
    {
        error = "";
        try
        {
            if (Directory.Exists(path))
            {
                ClearAttributes(path);
                Directory.Delete(path, true);
            }
            else if (File.Exists(path))
            {
                File.SetAttributes(path, FileAttributes.Normal);
                File.Delete(path);
            }
            return !Directory.Exists(path) && !File.Exists(path);
        }
        catch (Exception ex)
        {
            error = ex.Message;
            return false;
        }
    }

    private static void ClearAttributes(string dir)
    {
        try
        {
            var di = new DirectoryInfo(dir);
            di.Attributes = FileAttributes.Normal;
            foreach (var fi in di.EnumerateFileSystemInfos("*", new EnumerationOptions { RecurseSubdirectories = true, IgnoreInaccessible = true, AttributesToSkip = 0 }))
            {
                try { fi.Attributes = FileAttributes.Normal; } catch { }
            }
        }
        catch { }
    }

    private static void TakeOwnershipFs(string path)
    {
        // .NET em vez de "takeown /D S": a letra de confirmação muda com o idioma do Windows (S/Y/O…)
        var n = FsOwnership.TakeRecursive(path);
        Log.Info("Posse tomada de " + n + " itens em " + path);
    }

    private static bool ScheduleDeleteOnReboot(string path)
    {
        var ok = true;
        if (File.Exists(path))
            return NativeMethods.MoveFileExW(path, null, NativeMethods.MOVEFILE_DELAY_UNTIL_REBOOT);

        if (!Directory.Exists(path)) return true;
        var dirs = new List<string>();
        var stack = new Stack<string>();
        stack.Push(path);
        while (stack.Count > 0)
        {
            var d = stack.Pop();
            dirs.Add(d);
            try
            {
                foreach (var f in Directory.EnumerateFiles(d))
                    ok &= NativeMethods.MoveFileExW(f, null, NativeMethods.MOVEFILE_DELAY_UNTIL_REBOOT);
                foreach (var s in Directory.EnumerateDirectories(d)) stack.Push(s);
            }
            catch { ok = false; }
        }
        foreach (var d in dirs.OrderByDescending(d => d.Length))
            ok &= NativeMethods.MoveFileExW(d, null, NativeMethods.MOVEFILE_DELAY_UNTIL_REBOOT);
        return ok;
    }

    // ------------------------------------------------------------------------------------------------ registry

    /// <summary>Exporta a chave para .reg antes de mexer nela. Retorna falso se o backup não pôde ser feito.</summary>
    internal static bool BackupKey(string fullPath, BackupSession session, string kind = BackupKinds.Registry, string label = "", string? onlyValue = null)
    {
        try
        {
            Directory.CreateDirectory(session.Folder);
            var baseName = BackupSession.SafeFileName(fullPath);
            var file = Path.Combine(session.Folder, baseName + ".reg");
            for (var i = 2; File.Exists(file); i++) file = Path.Combine(session.Folder, baseName + " (" + i + ").reg");
            var (code, output) = ProcessUtil.Run("reg.exe", "export \"" + fullPath + "\" \"" + file + "\" /y", 30000);
            if (code != 0 || !File.Exists(file))
            {
                Log.Warn("Backup do registro falhou para " + fullPath + ": " + output);
                return false;
            }
            if (onlyValue is not null) FilterRegToValue(file, onlyValue);
            session.Add(kind, fullPath, Path.GetFileName(file), label);
            return true;
        }
        catch (Exception ex)
        {
            Log.Warn("Backup do registro falhou para " + fullPath + ": " + ex.Message);
            return false;
        }
    }

    /// <summary>
    /// Reescreve o .reg exportado deixando só a chave principal e o valor indicado, para que restaurar
    /// traga de volta apenas o que foi removido (e não outros valores apagados depois).
    /// </summary>
    internal static void FilterRegToValue(string regFile, string valueName)
    {
        try
        {
            var text = BackupService.ReadRegText(regFile);
            var lines = text.Replace("\r\n", "\n").Split('\n');
            var prefix = valueName.Length == 0 ? "@=" : "\"" + valueName.Replace("\\", "\\\\").Replace("\"", "\\\"") + "\"=";
            var output = new System.Text.StringBuilder();
            var section = 0;
            var keeping = false;
            var continuation = false;
            foreach (var line in lines)
            {
                if (!continuation && line.StartsWith('['))
                {
                    section++;
                    if (section == 1) output.Append(line).Append("\r\n");
                    keeping = false;
                    continue;
                }
                if (section == 0) { output.Append(line).Append("\r\n"); continue; } // cabeçalho
                if (section > 1) continue; // subchaves não interessam
                if (!continuation) keeping = line.StartsWith(prefix, StringComparison.Ordinal);
                if (keeping) output.Append(line).Append("\r\n");
                continuation = line.EndsWith('\\');
            }
            File.WriteAllText(regFile, output.ToString().TrimEnd() + "\r\n\r\n", System.Text.Encoding.Unicode);
        }
        catch (Exception ex) { Log.Warn("Não foi possível filtrar o backup " + regFile + ": " + ex.Message); }
    }

    private static string NormSimple(string s) => string.Concat(s.ToLowerInvariant().Where(char.IsLetterOrDigit));

    /// <summary>Trava final: nunca apagar a entrada de desinstalação de OUTRO programa que continua instalado.</summary>
    internal static string? OtherProgramGuard(string fullKey, string appName)
    {
        if (!fullKey.Contains(@"\Uninstall\", StringComparison.OrdinalIgnoreCase)) return null;
        using var k = RegistryPath.Open(fullKey);
        if (k is null) return null;
        var dn = RegistryPath.ReadString(k, "DisplayName").Trim();
        if (dn.Length == 0 || NormSimple(dn) == NormSimple(appName)) return null;
        var loc = Environment.ExpandEnvironmentVariables(RegistryPath.ReadString(k, "InstallLocation").Trim().Trim('"'));
        var (exe, _) = CommandLine.Split(Environment.ExpandEnvironmentVariables(RegistryPath.ReadString(k, "UninstallString")));
        var installed = (loc.Length > 3 && (Directory.Exists(loc) || File.Exists(loc)))
                        || (exe.Length > 3 && Path.IsPathRooted(exe) && File.Exists(exe)
                            && !exe.Contains(@"\Windows\", StringComparison.OrdinalIgnoreCase));
        return installed ? dn : null;
    }

    private static Outcome DeleteRegistryKey(LeftoverItem item, bool force, BackupSession session, string appName)
    {
        var full = item.Path.TrimEnd('\\');
        if (!RegistryPath.Exists(full)) return Outcome.Done;
        if (OtherProgramGuard(full, appName) is { } other)
            return Outcome.Fail(L.T("recusado: é a entrada de \"") + other + L.T("\", outro programa que continua instalado"));

        var (root, sub) = RegistryPath.Parse(full);
        var idx = sub.LastIndexOf('\\');
        if (idx <= 0) return Outcome.Fail(L.T("recusado: chave de nível superior"));
        if (!BackupKey(full, session)) return Outcome.Fail(L.T("recusado: não foi possível fazer o backup da chave"));
        var parentSub = sub[..idx];
        var name = sub[(idx + 1)..];

        if (TryDeleteKey(root, parentSub, name, out var err)) return Outcome.Done;
        if (!force) return Outcome.Fail(err);

        RegistryPath.TakeOwnershipRecursive(full);
        return TryDeleteKey(root, parentSub, name, out err) ? Outcome.Done : Outcome.Fail(err);
    }

    private static bool TryDeleteKey(RegistryKey root, string parentSub, string name, out string error)
    {
        error = "";
        try
        {
            using var parent = root.OpenSubKey(parentSub, true);
            if (parent is null) { error = L.T("chave pai inacessível"); return false; }
            parent.DeleteSubKeyTree(name, false);
            using var check = parent.OpenSubKey(name);
            if (check is not null) { error = L.T("a chave continua existindo"); return false; }
            return true;
        }
        catch (Exception ex) { error = ex.Message; return false; }
    }

    private static Outcome DeleteRegistryValue(LeftoverItem item, bool force, BackupSession session)
    {
        var full = item.Path.TrimEnd('\\');
        using (var check = RegistryPath.Open(full))
        {
            if (check is null) return Outcome.Done;
            if (check.GetValue(item.ValueName) is null && !RegistryPath.SafeValueNames(check).Contains(item.ValueName)) return Outcome.Done;
        }
        if (!BackupKey(full, session, label: L.T("Valor \"") + item.ValueName + L.T("\" em ") + full, onlyValue: item.ValueName))
            return Outcome.Fail(L.T("recusado: não foi possível fazer o backup"));

        if (TryDeleteValue(full, item.ValueName, out var err)) return Outcome.Done;
        if (!force) return Outcome.Fail(err);
        RegistryPath.TakeOwnershipRecursive(full);
        return TryDeleteValue(full, item.ValueName, out err) ? Outcome.Done : Outcome.Fail(err);
    }

    private static bool TryDeleteValue(string full, string valueName, out string error)
    {
        error = "";
        try
        {
            using var k = RegistryPath.Open(full, writable: true);
            if (k is null) { error = L.T("chave inacessível"); return false; }
            k.DeleteValue(valueName, false);
            return true;
        }
        catch (Exception ex) { error = ex.Message; return false; }
    }

    // ------------------------------------------------------------------------------------------------ services / tasks / PATH

    private static Outcome DeleteService(LeftoverItem item, bool force, BackupSession session)
    {
        var name = item.Path;
        var key = @"HKEY_LOCAL_MACHINE\SYSTEM\CurrentControlSet\Services\" + name;
        if (!RegistryPath.Exists(key)) return Outcome.Done;
        if (!BackupKey(key, session, BackupKinds.Service, L.T("Serviço ") + name))
            return Outcome.Fail(L.T("recusado: não foi possível fazer o backup do serviço"));

        if (force)
        {
            using var k = RegistryPath.Open(key);
            var image = Environment.ExpandEnvironmentVariables(RegistryPath.ReadString(k, "ImagePath"));
            var (exe, _) = CommandLine.Split(image);
            if (exe.Length > 0 && File.Exists(exe) && !exe.Contains("svchost", StringComparison.OrdinalIgnoreCase))
                ProcessUtil.KillProcessesUnder(exe);
        }

        ProcessUtil.Run("sc.exe", "stop \"" + name + "\"", 30000);
        var deadline = DateTime.UtcNow.AddSeconds(15);
        while (DateTime.UtcNow < deadline)
        {
            var (_, q) = ProcessUtil.Run("sc.exe", "query \"" + name + "\"", 10000);
            if (!q.Contains("RUNNING", StringComparison.OrdinalIgnoreCase) && !q.Contains("STOP_PENDING", StringComparison.OrdinalIgnoreCase)) break;
            Thread.Sleep(500);
        }

        var (code, output) = ProcessUtil.Run("sc.exe", "delete \"" + name + "\"", 30000);
        if (code == 0) return Outcome.Done;
        if (code == 1072 || output.Contains("1072")) return new Outcome(true, true, ""); // marcado para exclusão
        if (!RegistryPath.Exists(key)) return Outcome.Done;

        if (force)
        {
            // último recurso: remove a chave do serviço (efetiva na reinicialização)
            RegistryPath.TakeOwnershipRecursive(key);
            var (root, sub) = RegistryPath.Parse(key);
            var idx = sub.LastIndexOf('\\');
            if (TryDeleteKey(root, sub[..idx], sub[(idx + 1)..], out _)) return new Outcome(true, true, "");
        }
        return Outcome.Fail(output.Length > 0 ? output : L.T("sc delete retornou ") + code);
    }

    private static Outcome DeleteTask(LeftoverItem item, BackupSession session)
    {
        if (!BackupTask(item.Path, session)) return Outcome.Fail(L.T("recusado: não foi possível fazer o backup da tarefa"));
        var (code, output) = ProcessUtil.Run("schtasks.exe", "/Delete /TN \"" + item.Path + "\" /F", 30000);
        if (code == 0) return Outcome.Done;
        var file = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "System32", "Tasks", item.Path.TrimStart('\\'));
        if (!File.Exists(file)) return Outcome.Done;
        return Outcome.Fail(output.Length > 0 ? output : "schtasks retornou " + code);
    }

    /// <summary>Guarda a definição XML da tarefa (o arquivo original em System32\Tasks, ou a saída do schtasks).</summary>
    internal static bool BackupTask(string taskPath, BackupSession session)
    {
        try
        {
            Directory.CreateDirectory(session.Folder);
            var dest = Path.Combine(session.Folder, "tarefa " + BackupSession.SafeFileName(taskPath.TrimStart('\\')) + ".xml");
            var src = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "System32", "Tasks", taskPath.TrimStart('\\'));
            var saved = false;
            try
            {
                if (File.Exists(src)) { File.Copy(src, dest, true); saved = true; }
            }
            catch { }
            if (!saved)
            {
                var (code, xml) = ProcessUtil.Run("schtasks.exe", "/Query /TN \"" + taskPath + "\" /XML", 30000);
                if (code != 0 || !xml.Contains("<Task", StringComparison.Ordinal)) return false;
                File.WriteAllText(dest, xml.Trim(), System.Text.Encoding.Unicode);
            }
            session.Add(BackupKinds.Task, taskPath, Path.GetFileName(dest), L.T("Tarefa ") + taskPath);
            return true;
        }
        catch (Exception ex)
        {
            Log.Warn("Backup da tarefa falhou para " + taskPath + ": " + ex.Message);
            return false;
        }
    }

    private static Outcome RemovePathEntry(LeftoverItem item, BackupSession session)
    {
        var key = item.ValueName;
        if (!BackupKey(key, session, label: L.T("PATH antes de remover \"") + item.Path + "\"", onlyValue: "Path"))
            return Outcome.Fail(L.T("recusado: não foi possível fazer o backup"));
        try
        {
            using var k = RegistryPath.Open(key, writable: true);
            if (k is null) return Outcome.Fail(L.T("chave de ambiente inacessível"));
            var raw = k.GetValue("Path", "", RegistryValueOptions.DoNotExpandEnvironmentNames) as string ?? "";
            var kind = k.GetValueKind("Path");
            var target = item.Path.Trim().TrimEnd('\\');
            var kept = raw.Split(';').Where(s => !s.Trim().TrimEnd('\\').Equals(target, StringComparison.OrdinalIgnoreCase)).ToList();
            var newValue = string.Join(";", kept.Where(s => s.Trim().Length > 0));
            if (newValue.Length == 0) return Outcome.Fail(L.T("recusado: o PATH ficaria vazio"));
            k.SetValue("Path", newValue, kind == RegistryValueKind.ExpandString ? RegistryValueKind.ExpandString : RegistryValueKind.String);
            return Outcome.Done;
        }
        catch (Exception ex) { return Outcome.Fail(ex.Message); }
    }

    private static void BroadcastEnvironmentChange()
    {
        try
        {
            NativeMethods.SendMessageTimeoutW((IntPtr)NativeMethods.HWND_BROADCAST, NativeMethods.WM_SETTINGCHANGE, IntPtr.Zero,
                "Environment", NativeMethods.SMTO_ABORTIFHUNG, 3000, out _);
        }
        catch { }
    }
}

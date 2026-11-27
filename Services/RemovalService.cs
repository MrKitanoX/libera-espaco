using System.Diagnostics;
using LiberaEspaco.Models;
using LiberaEspaco.Native;
using Microsoft.Win32;

namespace LiberaEspaco.Services;

public sealed class RemovalSummary
{
    public int Removed { get; set; }
    public int Scheduled { get; set; }
    public int Failed { get; set; }
    public long BytesFreed { get; set; }
    public string BackupFolder { get; set; } = "";
    public bool RebootRecommended => Scheduled > 0;
}

/// <summary>Remove os resquícios selecionados. Com "force" finaliza processos, toma posse e agenda exclusão na reinicialização.</summary>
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

        foreach (var item in items.OrderBy(i => Order(i.Kind)).ThenByDescending(i => i.Path.Length))
        {
            ct.ThrowIfCancellationRequested();
            progress?.Report("Removendo " + item.KindText.ToLowerInvariant() + ": " + item.Display);
            try
            {
                (bool Ok, bool Scheduled, string Error) outcome = item.Kind switch
                {
                    LeftoverKind.Folder or LeftoverKind.File or LeftoverKind.Shortcut => DeletePath(item, force),
                    LeftoverKind.RegistryKey => DeleteRegistryKey(item, force, summary.BackupFolder),
                    LeftoverKind.RegistryValue => DeleteRegistryValue(item, force, summary.BackupFolder),
                    LeftoverKind.Service => DeleteService(item, force),
                    LeftoverKind.ScheduledTask => DeleteTask(item),
                    LeftoverKind.PathEntry => RemovePathEntry(item, summary.BackupFolder),
                    _ => (false, false, "tipo não suportado")
                };

                if (outcome.Ok)
                {
                    item.Status = outcome.Scheduled ? "Agendado para a reinicialização" : "Removido";
                    item.Failed = false;
                    if (outcome.Scheduled) summary.Scheduled++; else { summary.Removed++; summary.BytesFreed += item.SizeBytes; }
                    Log.Info((outcome.Scheduled ? "Agendado: " : "Removido: ") + item.KindText + " " + item.Display);
                }
                else
                {
                    item.Status = "Falhou: " + outcome.Error;
                    item.Failed = true;
                    summary.Failed++;
                    Log.Warn("Falha ao remover " + item.KindText + " " + item.Display + ": " + outcome.Error);
                }
            }
            catch (OperationCanceledException) { throw; }
            catch (Exception ex)
            {
                item.Status = "Falhou: " + ex.Message;
                item.Failed = true;
                summary.Failed++;
                Log.Error("Erro ao remover " + item.Display, ex);
            }
        }

        if (items.Any(i => i.Kind == LeftoverKind.PathEntry && !i.Failed))
            BroadcastEnvironmentChange();

        return summary;
    }

    // ------------------------------------------------------------------------------------------------ files

    private static (bool Ok, bool Scheduled, string Error) DeletePath(LeftoverItem item, bool force)
    {
        var path = item.Path;
        if (!Directory.Exists(path) && !File.Exists(path)) return (true, false, "");

        if (force) ProcessUtil.KillProcessesUnder(path);

        if (TryDelete(path, out var err)) return (true, false, "");
        if (!force) return (false, false, err);

        // modo forçado: finaliza processos, toma posse, tenta de novo, senão agenda para o boot
        ProcessUtil.KillProcessesUnder(path);
        Thread.Sleep(400);
        TakeOwnershipFs(path);
        if (TryDelete(path, out err)) return (true, false, "");

        return ScheduleDeleteOnReboot(path) ? (true, true, "") : (false, false, err);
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
        var quoted = "\"" + path + "\"";
        var isDir = Directory.Exists(path);
        ProcessUtil.Run("takeown.exe", "/F " + quoted + (isDir ? " /R /D S" : ""), 120000);
        ProcessUtil.Run("icacls.exe", quoted + " /grant *S-1-5-32-544:F" + (isDir ? " /T" : "") + " /C /Q", 120000);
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

    private static void BackupKey(string fullPath, string backupFolder)
    {
        try
        {
            Directory.CreateDirectory(backupFolder);
            var name = string.Concat(fullPath.Select(c => Path.GetInvalidFileNameChars().Contains(c) ? '_' : c));
            if (name.Length > 150) name = name[..150] + "_" + fullPath.GetHashCode().ToString("x");
            var file = Path.Combine(backupFolder, name + ".reg");
            ProcessUtil.Run("reg.exe", "export \"" + fullPath + "\" \"" + file + "\" /y", 30000);
        }
        catch (Exception ex) { Log.Warn("Backup do registro falhou para " + fullPath + ": " + ex.Message); }
    }

    private static (bool Ok, bool Scheduled, string Error) DeleteRegistryKey(LeftoverItem item, bool force, string backupFolder)
    {
        var full = item.Path.TrimEnd('\\');
        if (!RegistryPath.Exists(full)) return (true, false, "");
        BackupKey(full, backupFolder);

        var (root, sub) = RegistryPath.Parse(full);
        var idx = sub.LastIndexOf('\\');
        if (idx <= 0) return (false, false, "recusado: chave de nível superior");
        var parentSub = sub[..idx];
        var name = sub[(idx + 1)..];

        string err;
        if (TryDeleteKey(root, parentSub, name, out err)) return (true, false, "");
        if (!force) return (false, false, err);

        RegistryPath.TakeOwnershipRecursive(full);
        return TryDeleteKey(root, parentSub, name, out err) ? (true, false, "") : (false, false, err);
    }

    private static bool TryDeleteKey(RegistryKey root, string parentSub, string name, out string error)
    {
        error = "";
        try
        {
            using var parent = root.OpenSubKey(parentSub, true);
            if (parent is null) { error = "chave pai inacessível"; return false; }
            parent.DeleteSubKeyTree(name, false);
            using var check = parent.OpenSubKey(name);
            if (check is not null) { error = "a chave continua existindo"; return false; }
            return true;
        }
        catch (Exception ex) { error = ex.Message; return false; }
    }

    private static (bool Ok, bool Scheduled, string Error) DeleteRegistryValue(LeftoverItem item, bool force, string backupFolder)
    {
        var full = item.Path.TrimEnd('\\');
        using (var check = RegistryPath.Open(full))
        {
            if (check is null) return (true, false, "");
            if (check.GetValue(item.ValueName) is null && !RegistryPath.SafeValueNames(check).Contains(item.ValueName)) return (true, false, "");
        }
        BackupKey(full, backupFolder);

        string err;
        if (TryDeleteValue(full, item.ValueName, out err)) return (true, false, "");
        if (!force) return (false, false, err);
        RegistryPath.TakeOwnershipRecursive(full);
        return TryDeleteValue(full, item.ValueName, out err) ? (true, false, "") : (false, false, err);
    }

    private static bool TryDeleteValue(string full, string valueName, out string error)
    {
        error = "";
        try
        {
            using var k = RegistryPath.Open(full, writable: true);
            if (k is null) { error = "chave inacessível"; return false; }
            k.DeleteValue(valueName, false);
            return true;
        }
        catch (Exception ex) { error = ex.Message; return false; }
    }

    // ------------------------------------------------------------------------------------------------ services / tasks / PATH

    private static (bool Ok, bool Scheduled, string Error) DeleteService(LeftoverItem item, bool force)
    {
        var name = item.Path;
        var key = @"HKEY_LOCAL_MACHINE\SYSTEM\CurrentControlSet\Services\" + name;
        if (!RegistryPath.Exists(key)) return (true, false, "");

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
        if (code == 0) return (true, false, "");
        if (code == 1072 || output.Contains("1072")) return (true, true, ""); // marcado para exclusão
        if (!RegistryPath.Exists(key)) return (true, false, "");

        if (force)
        {
            // último recurso: remove a chave do serviço (efetiva na reinicialização)
            RegistryPath.TakeOwnershipRecursive(key);
            var (root, sub) = RegistryPath.Parse(key);
            var idx = sub.LastIndexOf('\\');
            if (TryDeleteKey(root, sub[..idx], sub[(idx + 1)..], out _)) return (true, true, "");
        }
        return (false, false, output.Length > 0 ? output : "sc delete retornou " + code);
    }

    private static (bool Ok, bool Scheduled, string Error) DeleteTask(LeftoverItem item)
    {
        var (code, output) = ProcessUtil.Run("schtasks.exe", "/Delete /TN \"" + item.Path + "\" /F", 30000);
        if (code == 0) return (true, false, "");
        var file = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "System32", "Tasks", item.Path.TrimStart('\\'));
        if (!File.Exists(file)) return (true, false, "");
        return (false, false, output.Length > 0 ? output : "schtasks retornou " + code);
    }

    private static (bool Ok, bool Scheduled, string Error) RemovePathEntry(LeftoverItem item, string backupFolder)
    {
        var key = item.ValueName;
        BackupKey(key, backupFolder);
        try
        {
            using var k = RegistryPath.Open(key, writable: true);
            if (k is null) return (false, false, "chave de ambiente inacessível");
            var raw = k.GetValue("Path", "", RegistryValueOptions.DoNotExpandEnvironmentNames) as string ?? "";
            var kind = k.GetValueKind("Path");
            var target = item.Path.Trim().TrimEnd('\\');
            var kept = raw.Split(';').Where(s => !s.Trim().TrimEnd('\\').Equals(target, StringComparison.OrdinalIgnoreCase)).ToList();
            var newValue = string.Join(";", kept.Where(s => s.Trim().Length > 0));
            if (newValue.Length == 0) return (false, false, "recusado: o PATH ficaria vazio");
            k.SetValue("Path", newValue, kind == RegistryValueKind.ExpandString ? RegistryValueKind.ExpandString : RegistryValueKind.String);
            return (true, false, "");
        }
        catch (Exception ex) { return (false, false, ex.Message); }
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

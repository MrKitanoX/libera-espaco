using System.Diagnostics;
using System.Security.AccessControl;
using System.Security.Principal;
using Microsoft.Win32;

namespace LiberaEspaco.Services;

/// <summary>Converte caminhos completos de registro (HKEY_LOCAL_MACHINE\...) em chaves abertas na visão de 64 bits.</summary>
public static class RegistryPath
{
    public static (RegistryKey Root, string SubKey) Parse(string fullPath)
    {
        var path = fullPath.Trim().TrimEnd('\\');
        var idx = path.IndexOf('\\');
        var rootName = idx < 0 ? path : path[..idx];
        var sub = idx < 0 ? "" : path[(idx + 1)..];

        var hive = rootName.ToUpperInvariant() switch
        {
            "HKEY_LOCAL_MACHINE" or "HKLM" => RegistryHive.LocalMachine,
            "HKEY_CURRENT_USER" or "HKCU" => RegistryHive.CurrentUser,
            "HKEY_CLASSES_ROOT" or "HKCR" => RegistryHive.ClassesRoot,
            "HKEY_USERS" or "HKU" => RegistryHive.Users,
            "HKEY_CURRENT_CONFIG" or "HKCC" => RegistryHive.CurrentConfig,
            _ => throw new ArgumentException("Raiz de registro desconhecida: " + rootName)
        };
        return (RegistryKey.OpenBaseKey(hive, RegistryView.Registry64), sub);
    }

    public static RegistryKey? Open(string fullPath, bool writable = false)
    {
        try
        {
            var (root, sub) = Parse(fullPath);
            return sub.Length == 0 ? root : root.OpenSubKey(sub, writable);
        }
        catch { return null; }
    }

    public static RegistryKey? Open(string fullPath, RegistryRights rights)
    {
        try
        {
            var (root, sub) = Parse(fullPath);
            return root.OpenSubKey(sub, RegistryKeyPermissionCheck.ReadWriteSubTree, rights);
        }
        catch { return null; }
    }

    public static bool Exists(string fullPath)
    {
        using var k = Open(fullPath);
        return k is not null;
    }

    public static string[] SafeSubKeyNames(RegistryKey? key)
    {
        try { return key?.GetSubKeyNames() ?? []; } catch { return []; }
    }

    public static string[] SafeValueNames(RegistryKey? key)
    {
        try { return key?.GetValueNames() ?? []; } catch { return []; }
    }

    public static string ReadString(RegistryKey? key, string name)
    {
        try
        {
            var v = key?.GetValue(name, null, RegistryValueOptions.DoNotExpandEnvironmentNames);
            return v switch
            {
                null => "",
                string s => s,
                string[] arr => string.Join("\n", arr),
                byte[] => "",
                _ => v.ToString() ?? ""
            };
        }
        catch { return ""; }
    }

    public static string ValueAsSearchableText(RegistryKey key, string valueName)
    {
        try
        {
            var v = key.GetValue(valueName, null, RegistryValueOptions.DoNotExpandEnvironmentNames);
            return v switch
            {
                string s => s,
                string[] arr => string.Join("|", arr),
                byte[] bytes when bytes.Length is > 1 and < 8192 => System.Text.Encoding.Unicode.GetString(bytes),
                _ => ""
            };
        }
        catch { return ""; }
    }

    public static SecurityIdentifier AdministratorsSid { get; } = new(WellKnownSidType.BuiltinAdministratorsSid, null);

    /// <summary>Toma posse de uma chave (e subchaves) e concede controle total aos Administradores.</summary>
    public static void TakeOwnershipRecursive(string fullPath)
    {
        Native.Privileges.EnableAllForRemoval();
        var (root, sub) = Parse(fullPath);
        TakeOwnershipRecursive(root, sub);
    }

    private static void TakeOwnershipRecursive(RegistryKey root, string sub)
    {
        try
        {
            using (var k = root.OpenSubKey(sub, RegistryKeyPermissionCheck.ReadWriteSubTree, RegistryRights.TakeOwnership))
            {
                if (k is null) return;
                var owner = new RegistrySecurity();
                owner.SetOwner(AdministratorsSid);
                k.SetAccessControl(owner);
            }
            using (var k = root.OpenSubKey(sub, RegistryKeyPermissionCheck.ReadWriteSubTree,
                       RegistryRights.ChangePermissions | RegistryRights.ReadPermissions))
            {
                if (k is null) return;
                var sec = k.GetAccessControl(AccessControlSections.Access);
                sec.AddAccessRule(new RegistryAccessRule(AdministratorsSid, RegistryRights.FullControl,
                    InheritanceFlags.ContainerInherit, PropagationFlags.None, AccessControlType.Allow));
                k.SetAccessControl(sec);
            }
        }
        catch (Exception ex)
        {
            Log.Warn("Não foi possível tomar posse de " + sub + ": " + ex.Message);
        }

        try
        {
            using var k = root.OpenSubKey(sub, RegistryKeyPermissionCheck.ReadSubTree, RegistryRights.EnumerateSubKeys);
            foreach (var child in SafeSubKeyNames(k))
                TakeOwnershipRecursive(root, sub + "\\" + child);
        }
        catch { }
    }
}

public static class ProcessUtil
{
    public static string? SafeMainModulePath(Process p)
    {
        try { return p.MainModule?.FileName; } catch { return null; }
    }

    /// <summary>Finaliza processos cujo executável está dentro da pasta (ou é o arquivo) informado.</summary>
    public static int KillProcessesUnder(string path)
    {
        var killed = 0;
        var target = path.TrimEnd('\\');
        var self = Environment.ProcessId;
        foreach (var p in Process.GetProcesses())
        {
            try
            {
                if (p.Id == self) continue;
                var exe = SafeMainModulePath(p);
                if (exe is null) continue;
                var under = exe.Equals(target, StringComparison.OrdinalIgnoreCase)
                            || exe.StartsWith(target + "\\", StringComparison.OrdinalIgnoreCase);
                if (!under) continue;
                Log.Info("Finalizando processo " + p.ProcessName + " (" + p.Id + ") em " + exe);
                p.Kill(true);
                p.WaitForExit(5000);
                killed++;
            }
            catch (Exception ex) { Log.Warn("Falha ao finalizar processo " + p.Id + ": " + ex.Message); }
            finally { p.Dispose(); }
        }
        return killed;
    }

    /// <summary>
    /// Caminho completo de uma ferramenta do Windows chamada só pelo nome. Sem isto, um arquivo de mesmo nome na pasta do
    /// LiberaEspaço (que roda como administrador) seria executado no lugar dela. Nome desconhecido volta como veio.
    /// </summary>
    public static string SystemTool(string file)
    {
        if (file.Contains('\\') || file.Contains('/')) return file;
        var name = file.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) ? file : file + ".exe";
        string[] folders =
        [
            Environment.SystemDirectory, Path.Combine(Environment.SystemDirectory, @"WindowsPowerShell\v1.0"),
            Environment.GetFolderPath(Environment.SpecialFolder.Windows),
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), @"Microsoft\WindowsApps")
        ];
        return folders.Select(f => Path.Combine(f, name)).FirstOrDefault(File.Exists) ?? file;
    }

    public static (int ExitCode, string Output) Run(string file, string args, int timeoutMs = 60000)
    {
        try
        {
            var psi = new ProcessStartInfo(SystemTool(file), args)
            {
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                StandardOutputEncoding = System.Text.Encoding.UTF8,
                StandardErrorEncoding = System.Text.Encoding.UTF8
            };
            using var p = Process.Start(psi);
            if (p is null) return (-1, L.T("não foi possível iniciar ") + file);
            var stdout = p.StandardOutput.ReadToEndAsync();
            var stderr = p.StandardError.ReadToEndAsync();
            if (!p.WaitForExit(timeoutMs))
            {
                try { p.Kill(true); } catch { }
                return (-2, L.T("tempo esgotado"));
            }
            return (p.ExitCode, (stdout.Result + "\n" + stderr.Result).Trim());
        }
        catch (Exception ex) { return (-1, ex.Message); }
    }

    public static void OpenUrl(string url)
    {
        try { Process.Start(new ProcessStartInfo(url) { UseShellExecute = true }); }
        catch (Exception ex) { Log.Error("Falha ao abrir URL", ex); }
    }

    public static void GoogleSearch(string query)
        => OpenUrl("https://www.google.com/search?q=" + Uri.EscapeDataString(query));

    public static void OpenFolder(string path)
    {
        try
        {
            if (Directory.Exists(path)) Process.Start(SystemTool("explorer.exe"), "\"" + path + "\"");
            else if (File.Exists(path)) Process.Start(SystemTool("explorer.exe"), "/select,\"" + path + "\"");
        }
        catch (Exception ex) { Log.Error("Falha ao abrir pasta", ex); }
    }

    public static void OpenRegistryKey(string fullPath)
    {
        try
        {
            using var k = Registry.CurrentUser.CreateSubKey(@"Software\Microsoft\Windows\CurrentVersion\Applets\Regedit");
            k?.SetValue("LastKey", fullPath);
            foreach (var p in Process.GetProcessesByName("regedit")) { try { p.Kill(); p.WaitForExit(2000); } catch { } }
            Process.Start(new ProcessStartInfo(SystemTool("regedit.exe")) { UseShellExecute = true });
        }
        catch (Exception ex) { Log.Error("Falha ao abrir o Editor do Registro", ex); }
    }
}

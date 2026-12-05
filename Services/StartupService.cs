using System.Diagnostics;
using System.Windows.Media;
using LiberaEspaco.Infrastructure;
using LiberaEspaco.Models;
using Microsoft.Win32;

namespace LiberaEspaco.Services;

public enum StartupSource { RunUser, RunMachine, RunMachine32, FolderUser, FolderCommon, Task, Service }

public sealed class StartupItem : ObservableObject
{
    public string Name { get; init; } = "";
    public string Command { get; init; } = "";
    public string TargetPath { get; init; } = "";
    public string Publisher { get; init; } = "";
    public StartupSource Source { get; init; }
    /// <summary>Chave Run, caminho do atalho, caminho da tarefa ou nome do serviço.</summary>
    public string Location { get; init; } = "";
    /// <summary>Nome do valor em Run, ou nome do arquivo na pasta Inicializar.</summary>
    public string ValueName { get; init; } = "";
    public string ApprovedKey { get; init; } = "";
    public bool RequiresAdmin { get; init; }
    public bool TargetExists { get; init; } = true;

    private bool _isEnabled;
    public bool IsEnabled { get => _isEnabled; set { if (Set(ref _isEnabled, value)) OnPropertyChanged(nameof(StateText)); } }

    private ImageSource? _icon;
    public ImageSource? Icon { get => _icon; set => Set(ref _icon, value); }

    private string _status = "";
    public string Status { get => _status; set => Set(ref _status, value); }

    private bool _failed;
    public bool Failed { get => _failed; set => Set(ref _failed, value); }

    /// <summary>Força a interface a reler o estado (quando uma alteração falha e o botão já tinha virado).</summary>
    public void Resync() => OnPropertyChanged(nameof(IsEnabled));

    public bool CanToggle => !RequiresAdmin || ViewModels.MainViewModel.IsElevated;
    public bool CanDelete => Source != StartupSource.Service && CanToggle;
    public string StateText => IsEnabled ? L.T("Ativado") : L.T("Desativado");
    public string PublisherText => Publisher.Length > 0 ? Publisher : L.T("Fabricante desconhecido");
    public string Initial => Name.Length > 0 ? Name[..1].ToUpperInvariant() : "?";

    public string Group => Source switch
    {
        StartupSource.Task => L.T("Tarefas agendadas (ao entrar ou ao ligar o PC)"),
        StartupSource.Service => L.T("Serviços de terceiros (início automático)"),
        _ => L.T("Programas que abrem ao entrar no Windows")
    };

    public string SourceText => Source switch
    {
        StartupSource.RunUser => L.T("Registro do usuário (Run)"),
        StartupSource.RunMachine => L.T("Registro da máquina (Run)"),
        StartupSource.RunMachine32 => L.T("Registro da máquina, 32 bits (Run)"),
        StartupSource.FolderUser => L.T("Pasta Inicializar do usuário"),
        StartupSource.FolderCommon => L.T("Pasta Inicializar de todos os usuários"),
        StartupSource.Task => L.T("Tarefa agendada"),
        StartupSource.Service => L.T("Serviço do Windows"),
        _ => ""
    };

    public string SearchBlob => (Name + " " + Publisher + " " + Command + " " + Location).ToLowerInvariant();
}

/// <summary>
/// Itens de inicialização. Ativar/desativar programas usa as chaves StartupApproved (o mesmo mecanismo do
/// Gerenciador de Tarefas); tarefas são ativadas/desativadas no Agendador; serviços trocam entre Automático e Manual.
/// </summary>
public static class StartupService
{
    private const string HKCU = "HKEY_CURRENT_USER";
    private const string HKLM = "HKEY_LOCAL_MACHINE";
    private const string RunPath = @"\Software\Microsoft\Windows\CurrentVersion\Run";
    private const string ApprovedRoot = @"\Software\Microsoft\Windows\CurrentVersion\Explorer\StartupApproved";

    public static Task<List<StartupItem>> LoadAsync() => Task.Run(Load);

    public static List<StartupItem> Load()
    {
        var items = new List<StartupItem>();
        try { items.AddRange(ReadRun(HKCU + RunPath, HKCU + ApprovedRoot + @"\Run", StartupSource.RunUser, false)); } catch (Exception ex) { Log.Warn("Run (usuário): " + ex.Message); }
        try { items.AddRange(ReadRun(HKLM + @"\SOFTWARE\Microsoft\Windows\CurrentVersion\Run", HKLM + ApprovedRoot + @"\Run", StartupSource.RunMachine, true)); } catch (Exception ex) { Log.Warn("Run (máquina): " + ex.Message); }
        try { items.AddRange(ReadRun(HKLM + @"\SOFTWARE\WOW6432Node\Microsoft\Windows\CurrentVersion\Run", HKLM + ApprovedRoot + @"\Run32", StartupSource.RunMachine32, true)); } catch (Exception ex) { Log.Warn("Run32: " + ex.Message); }
        try { items.AddRange(ReadFolder(Environment.GetFolderPath(Environment.SpecialFolder.Startup), HKCU + ApprovedRoot + @"\StartupFolder", StartupSource.FolderUser, false)); } catch (Exception ex) { Log.Warn("Inicializar (usuário): " + ex.Message); }
        try { items.AddRange(ReadFolder(Environment.GetFolderPath(Environment.SpecialFolder.CommonStartup), HKLM + ApprovedRoot + @"\StartupFolder", StartupSource.FolderCommon, true)); } catch (Exception ex) { Log.Warn("Inicializar (todos): " + ex.Message); }
        try { items.AddRange(ReadTasks()); } catch (Exception ex) { Log.Warn("Tarefas: " + ex.Message); }
        try { items.AddRange(ReadServices()); } catch (Exception ex) { Log.Warn("Serviços: " + ex.Message); }
        return items;
    }

    // ------------------------------------------------------------------------------------------------ leitura

    /// <summary>Resolve o executável de uma linha de comando (inclusive rundll32 e nomes sem caminho) e o fabricante dele.</summary>
    public static (string Exe, string Publisher, bool Exists) Inspect(string command)
    {
        var expanded = Environment.ExpandEnvironmentVariables(command ?? "").Trim();
        var (exe, args) = CommandLine.Split(expanded);
        var name = Path.GetFileName(exe).ToLowerInvariant();
        if (name is "rundll32.exe" or "rundll32" && args.Length > 0)
        {
            // rundll32 "C:\x\y.dll",Entrada
            var dll = args.Split(',')[0].Trim().Trim('"');
            if (dll.Length > 0) exe = dll;
        }
        if (exe.Length > 0 && !Path.IsPathRooted(exe))
        {
            var found = (Environment.GetEnvironmentVariable("PATH") ?? "").Split(';', StringSplitOptions.RemoveEmptyEntries)
                .Select(d => Path.Combine(Environment.ExpandEnvironmentVariables(d.Trim()), exe))
                .FirstOrDefault(File.Exists);
            if (found is null && !exe.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
                found = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.System), exe + ".exe");
            exe = found ?? exe;
        }
        var exists = exe.Length > 0 && File.Exists(exe);
        var publisher = "";
        if (exists)
        {
            try { publisher = FileVersionInfo.GetVersionInfo(exe).CompanyName?.Trim() ?? ""; } catch { }
        }
        return (exe, publisher, exists);
    }

    private static bool ReadApproved(string approvedKey, string valueName)
    {
        using var k = RegistryPath.Open(approvedKey);
        if (k?.GetValue(valueName) is byte[] b && b.Length > 0) return (b[0] & 1) == 0;
        return true; // sem valor = ativado
    }

    private static IEnumerable<StartupItem> ReadRun(string runKey, string approvedKey, StartupSource source, bool machine)
    {
        using var k = RegistryPath.Open(runKey);
        if (k is null) yield break;
        foreach (var name in RegistryPath.SafeValueNames(k))
        {
            if (name.Length == 0) continue;
            var cmd = RegistryPath.ReadString(k, name);
            if (cmd.Length == 0) continue;
            var (exe, pub, exists) = Inspect(cmd);
            yield return new StartupItem
            {
                Name = name, Command = cmd, TargetPath = exe, Publisher = pub, TargetExists = exists, Source = source,
                Location = runKey, ValueName = name, ApprovedKey = approvedKey, RequiresAdmin = machine,
                IsEnabled = ReadApproved(approvedKey, name)
            };
        }
    }

    private static IEnumerable<StartupItem> ReadFolder(string folder, string approvedKey, StartupSource source, bool machine)
    {
        if (string.IsNullOrEmpty(folder) || !Directory.Exists(folder)) yield break;
        dynamic? shell = null;
        try { var t = Type.GetTypeFromProgID("WScript.Shell"); if (t is not null) shell = Activator.CreateInstance(t); } catch { }

        foreach (var file in Directory.EnumerateFiles(folder))
        {
            var fileName = Path.GetFileName(file);
            if (fileName.Equals("desktop.ini", StringComparison.OrdinalIgnoreCase)) continue;
            var target = file;
            var args = "";
            if (fileName.EndsWith(".lnk", StringComparison.OrdinalIgnoreCase) && shell is not null)
            {
                try
                {
                    var lnk = shell.CreateShortcut(file);
                    target = (string)lnk.TargetPath ?? file;
                    args = (string)lnk.Arguments ?? "";
                }
                catch { }
            }
            var (exe, pub, exists) = Inspect("\"" + target + "\" " + args);
            yield return new StartupItem
            {
                Name = Path.GetFileNameWithoutExtension(file), Command = ("\"" + target + "\" " + args).Trim(), TargetPath = exe.Length > 0 ? exe : target,
                Publisher = pub, TargetExists = exists || File.Exists(target), Source = source,
                Location = file, ValueName = fileName, ApprovedKey = approvedKey, RequiresAdmin = machine,
                IsEnabled = ReadApproved(approvedKey, fileName)
            };
        }
    }

    private const int TriggerBoot = 8, TriggerLogon = 9;

    private static List<StartupItem> ReadTasks()
    {
        var list = new List<StartupItem>();
        var t = Type.GetTypeFromProgID("Schedule.Service");
        if (t is null) return list;
        dynamic svc = Activator.CreateInstance(t)!;
        svc.Connect();
        var stack = new Stack<dynamic>();
        stack.Push(svc.GetFolder("\\"));
        while (stack.Count > 0)
        {
            var folder = stack.Pop();
            string folderPath = folder.Path;
            if (folderPath.StartsWith(@"\Microsoft", StringComparison.OrdinalIgnoreCase)) continue;
            try { foreach (var sub in folder.GetFolders(0)) stack.Push(sub); } catch { }
            dynamic tasks;
            try { tasks = folder.GetTasks(1); } catch { continue; } // 1 = TASK_ENUM_HIDDEN
            foreach (var task in tasks)
            {
                try
                {
                    var def = task.Definition;
                    var atStartup = false;
                    foreach (var trig in def.Triggers)
                    {
                        int type = trig.Type;
                        if (type is TriggerBoot or TriggerLogon) { atStartup = true; break; }
                    }
                    if (!atStartup) continue;
                    string cmd = "", exePath = "";
                    foreach (var action in def.Actions)
                    {
                        if ((int)action.Type != 0) continue; // 0 = Exec
                        exePath = (string)action.Path ?? "";
                        cmd = ("\"" + exePath + "\" " + ((string)action.Arguments ?? "")).Trim();
                        break;
                    }
                    if (cmd.Length == 0) continue;
                    var (exe, pub, exists) = Inspect(cmd);
                    string path = task.Path;
                    list.Add(new StartupItem
                    {
                        Name = (string)task.Name, Command = cmd, TargetPath = exe, Publisher = pub, TargetExists = exists,
                        Source = StartupSource.Task, Location = path, RequiresAdmin = !UserOwnsTask(def),
                        IsEnabled = (bool)task.Enabled
                    });
                }
                catch { }
            }
        }
        return list;
    }

    /// <summary>Tarefas criadas pelo próprio usuário sem privilégio elevado podem ser alteradas sem administrador.</summary>
    private static bool UserOwnsTask(dynamic def)
    {
        try
        {
            string user = def.Principal.UserId ?? "";
            int runLevel = def.Principal.RunLevel; // 1 = highest
            var me = Environment.UserName;
            return runLevel == 0 && (user.EndsWith("\\" + me, StringComparison.OrdinalIgnoreCase) || user.Equals(me, StringComparison.OrdinalIgnoreCase)
                                     || user.Equals(System.Security.Principal.WindowsIdentity.GetCurrent().User?.Value, StringComparison.OrdinalIgnoreCase));
        }
        catch { return false; }
    }

    private static List<StartupItem> ReadServices()
    {
        var list = new List<StartupItem>();
        var disabledByUs = SettingsService.Current.DisabledServices.Select(d => d.Name).ToHashSet(StringComparer.OrdinalIgnoreCase);
        const string root = HKLM + @"\SYSTEM\CurrentControlSet\Services";
        using var k = RegistryPath.Open(root);
        if (k is null) return list;
        var windows = Environment.GetFolderPath(Environment.SpecialFolder.Windows);
        foreach (var name in RegistryPath.SafeSubKeyNames(k))
        {
            using var sk = k.OpenSubKey(name);
            if (sk is null) continue;
            var type = sk.GetValue("Type") as int? ?? 0;
            if ((type & 0x30) == 0) continue; // só serviços (não drivers)
            var start = sk.GetValue("Start") as int? ?? 4;
            var ours = disabledByUs.Contains(name);
            if (start != 2 && !(ours && start == 3)) continue;
            var image = RegistryPath.ReadString(sk, "ImagePath");
            if (image.Length == 0 || image.Contains("svchost", StringComparison.OrdinalIgnoreCase)) continue;
            var (exe, pub, exists) = Inspect(image);
            if (pub.Contains("Microsoft", StringComparison.OrdinalIgnoreCase)) continue;
            if (exe.StartsWith(windows + "\\", StringComparison.OrdinalIgnoreCase) && pub.Length == 0) continue;
            var display = ResolveIndirect(RegistryPath.ReadString(sk, "DisplayName"));
            list.Add(new StartupItem
            {
                Name = display.Length > 0 ? display : name, Command = image, TargetPath = exe, Publisher = pub, TargetExists = exists,
                Source = StartupSource.Service, Location = name, RequiresAdmin = true, IsEnabled = start == 2
            });
        }
        return list;
    }

    [System.Runtime.InteropServices.DllImport("shlwapi.dll", CharSet = System.Runtime.InteropServices.CharSet.Unicode)]
    private static extern int SHLoadIndirectString(string src, System.Text.StringBuilder outBuf, int cch, IntPtr reserved);

    private static string ResolveIndirect(string s)
    {
        if (!s.StartsWith('@')) return s;
        var sb = new System.Text.StringBuilder(512);
        if (SHLoadIndirectString(s, sb, sb.Capacity, IntPtr.Zero) == 0 && sb.Length > 0) return sb.ToString();
        // formato de driver: "@oem15.inf,%Chave%;Nome legível"
        var semi = s.LastIndexOf(';');
        return semi > 0 && semi < s.Length - 1 ? s[(semi + 1)..] : s;
    }

    // ------------------------------------------------------------------------------------------------ ações

    /// <summary>Ativa ou desativa o item. Retorna mensagem de erro, ou null.</summary>
    public static string? SetEnabled(StartupItem item, bool enabled)
    {
        try
        {
            switch (item.Source)
            {
                case StartupSource.Task:
                {
                    var t = Type.GetTypeFromProgID("Schedule.Service")!;
                    dynamic svc = Activator.CreateInstance(t)!;
                    svc.Connect();
                    var path = item.Location;
                    var idx = path.LastIndexOf('\\');
                    dynamic folder = svc.GetFolder(idx <= 0 ? "\\" : path[..idx]);
                    dynamic task = folder.GetTask(path[(idx + 1)..]);
                    task.Enabled = enabled;
                    return (bool)task.Enabled == enabled ? null : L.T("o Agendador não aceitou a alteração");
                }
                case StartupSource.Service:
                {
                    var settings = SettingsService.Current;
                    string mode;
                    if (enabled)
                    {
                        var rec = settings.DisabledServices.FirstOrDefault(d => d.Name.Equals(item.Location, StringComparison.OrdinalIgnoreCase));
                        mode = rec?.OriginalStart ?? "auto";
                    }
                    else
                    {
                        using var k = RegistryPath.Open(HKLM + @"\SYSTEM\CurrentControlSet\Services\" + item.Location);
                        var delayed = k?.GetValue("DelayedAutostart") as int? == 1;
                        settings.DisabledServices.RemoveAll(d => d.Name.Equals(item.Location, StringComparison.OrdinalIgnoreCase));
                        settings.DisabledServices.Add(new DisabledService { Name = item.Location, OriginalStart = delayed ? "delayed-auto" : "auto" });
                        mode = "demand";
                    }
                    var (code, output) = ProcessUtil.Run("sc.exe", "config \"" + item.Location + "\" start= " + mode, 30000);
                    if (code != 0) return output.Trim().Length > 0 ? output.Trim() : L.T("sc config retornou ") + code;
                    if (enabled) settings.DisabledServices.RemoveAll(d => d.Name.Equals(item.Location, StringComparison.OrdinalIgnoreCase));
                    SettingsService.Save();
                    return null;
                }
                default:
                {
                    using var k = RegistryPath.Open(item.ApprovedKey, writable: true) ?? CreateKey(item.ApprovedKey);
                    if (k is null) return L.T("não foi possível abrir ") + item.ApprovedKey;
                    var data = new byte[12];
                    if (enabled) data[0] = 0x02;
                    else
                    {
                        data[0] = 0x03;
                        BitConverter.GetBytes(DateTime.Now.ToFileTime()).CopyTo(data, 4);
                    }
                    k.SetValue(item.ValueName, data, RegistryValueKind.Binary);
                    return null;
                }
            }
        }
        catch (UnauthorizedAccessException) { return L.T("acesso negado (execute como administrador)"); }
        catch (System.Security.SecurityException) { return L.T("acesso negado (execute como administrador)"); }
        catch (Exception ex) { return ex.Message; }
    }

    private static RegistryKey? CreateKey(string fullPath)
    {
        var (root, sub) = RegistryPath.Parse(fullPath);
        return root.CreateSubKey(sub, true);
    }

    /// <summary>Remove a entrada (com backup). Serviços não são excluídos aqui.</summary>
    public static string? Delete(StartupItem item)
    {
        var session = new BackupSession(Path.Combine(Log.BackupDirectory, DateTime.Now.ToString("yyyyMMdd-HHmmss") + L.T(" Inicialização")), L.T("Inicialização: ") + item.Name);
        try
        {
            switch (item.Source)
            {
                case StartupSource.RunUser:
                case StartupSource.RunMachine:
                case StartupSource.RunMachine32:
                {
                    if (!RemovalService.BackupKey(item.Location, session, label: L.T("Inicialização: \"") + item.ValueName + L.T("\" em ") + item.Location, onlyValue: item.ValueName))
                        return L.T("não foi possível fazer o backup da chave Run");
                    using (var k = RegistryPath.Open(item.Location, writable: true)) k?.DeleteValue(item.ValueName, false);
                    using (var a = RegistryPath.Open(item.ApprovedKey, writable: true)) a?.DeleteValue(item.ValueName, false);
                    return null;
                }
                case StartupSource.FolderUser:
                case StartupSource.FolderCommon:
                {
                    if (!Native.RecycleBin.Send(item.Location, out var err)) return err;
                    session.Add(BackupKinds.Recycled, item.Location);
                    using (var a = RegistryPath.Open(item.ApprovedKey, writable: true)) a?.DeleteValue(item.ValueName, false);
                    return null;
                }
                case StartupSource.Task:
                {
                    if (!RemovalService.BackupTask(item.Location, session)) return L.T("não foi possível fazer o backup da tarefa");
                    var (code, output) = ProcessUtil.Run("schtasks.exe", "/Delete /TN \"" + item.Location + "\" /F", 30000);
                    return code == 0 ? null : output.Trim();
                }
                default:
                    return L.T("serviços não são excluídos aqui: desinstale o programa na página Programas");
            }
        }
        catch (UnauthorizedAccessException) { return L.T("acesso negado (execute como administrador)"); }
        catch (Exception ex) { return ex.Message; }
        finally { session.Save(); }
    }
}

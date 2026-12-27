using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;
using LiberaEspaco.Infrastructure;

namespace LiberaEspaco.Services;

/// <summary>Tipos de item registrados no manifesto de uma sessão de remoção.</summary>
public static class BackupKinds
{
    public const string Registry = "registry";   // chave/valor exportado em .reg
    public const string Service = "service";     // chave do serviço exportada em .reg
    public const string Task = "task";           // tarefa agendada exportada em .xml
    public const string Recycled = "recycled";   // arquivo/pasta movido para a Lixeira
    public const string Deleted = "deleted";     // arquivo/pasta apagado de vez (não restaurável)
}

public sealed class BackupEntry
{
    public string Kind { get; set; } = "";
    public string Target { get; set; } = "";
    public string File { get; set; } = "";
    public string Label { get; set; } = "";
}

public sealed class BackupManifest
{
    public string App { get; set; } = "";
    public DateTime Created { get; set; } = DateTime.Now;
    public List<BackupEntry> Items { get; set; } = [];
}

/// <summary>Coleta o que uma sessão de remoção salvou e grava o manifest.json na pasta de backup.</summary>
public sealed class BackupSession
{
    private readonly object _gate = new();
    public string Folder { get; }
    public BackupManifest Manifest { get; }

    public BackupSession(string folder, string appName)
    {
        Folder = folder;
        Manifest = new BackupManifest { App = appName, Created = DateTime.Now };
    }

    public void Add(string kind, string target, string file = "", string label = "")
    {
        lock (_gate) Manifest.Items.Add(new BackupEntry { Kind = kind, Target = target, File = file, Label = label });
    }

    public void Save()
    {
        lock (_gate)
        {
            if (Manifest.Items.Count == 0) return;
            try
            {
                Directory.CreateDirectory(Folder);
                File.WriteAllText(Path.Combine(Folder, "manifest.json"), JsonSerializer.Serialize(Manifest, BackupService.JsonOptions), Encoding.UTF8);
            }
            catch (Exception ex) { Log.Warn("Não foi possível gravar o manifesto do backup: " + ex.Message); }
        }
    }

    public static string SafeFileName(string text, int max = 140)
    {
        var name = string.Concat(text.Select(c => Path.GetInvalidFileNameChars().Contains(c) ? '_' : c)).Trim();
        if (name.Length > max) name = name[..max] + "_" + ((uint)text.GetHashCode()).ToString("x8");
        return name.Length == 0 ? "item" : name;
    }
}

// ---------------------------------------------------------------------------------------------------- leitura / restauração

public sealed class BackupItemVm : ObservableObject
{
    public BackupEntry Entry { get; init; } = new();
    public string FullFile { get; init; } = "";

    private bool _isSelected;
    public bool IsSelected { get => _isSelected; set => Set(ref _isSelected, value); }

    private string _status = "";
    public string Status { get => _status; set => Set(ref _status, value); }

    private bool _failed;
    public bool Failed { get => _failed; set => Set(ref _failed, value); }

    /// <summary>Aviso exibido ao lado (ex.: a pasta do programa não existe mais).</summary>
    public string Hint { get; init; } = "";

    public bool CanRestore => Entry.Kind is BackupKinds.Registry or BackupKinds.Service or BackupKinds.Task or BackupKinds.Recycled or DriverStoreService.BackupKind;

    public string KindText => Entry.Kind switch
    {
        BackupKinds.Registry => L.T("Registro"),
        BackupKinds.Service => L.T("Serviço"),
        BackupKinds.Task => L.T("Tarefa agendada"),
        BackupKinds.Recycled => L.T("Na Lixeira"),
        BackupKinds.Deleted => L.T("Apagado (sem backup)"),
        DriverStoreService.BackupKind => L.T("Driver"),
        _ => Entry.Kind
    };

    public string Title => Entry.Label.Length > 0 ? Entry.Label : Entry.Target;
}

public sealed class BackupSessionVm : ObservableObject
{
    public string Folder { get; init; } = "";
    public string App { get; init; } = "";
    public DateTime Created { get; init; }
    public List<BackupItemVm> Items { get; init; } = [];
    public bool IsLegacy { get; init; }

    public string DateText => Created.ToString(L.T("dd/MM/yyyy HH:mm"));
    public string Summary
    {
        get
        {
            var parts = new List<string>();
            void P(string kind, string sing, string plur)
            {
                var n = Items.Count(i => i.Entry.Kind == kind);
                if (n > 0) parts.Add(n + " " + L.T(n == 1 ? sing : plur));
            }
            P(BackupKinds.Registry, "chave de registro", "chaves de registro");
            P(BackupKinds.Service, L.T("serviço"), L.T("serviços"));
            P(BackupKinds.Task, "tarefa", "tarefas");
            P(BackupKinds.Recycled, "item na Lixeira", "itens na Lixeira");
            P(BackupKinds.Deleted, "item apagado", "itens apagados");
            P(DriverStoreService.BackupKind, "driver", "drivers");
            return parts.Count == 0 ? L.T("vazio") : string.Join(" • ", parts);
        }
    }
}

public static class BackupService
{
    public static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingDefault
    };

    private static readonly Regex KeyLine = new(@"^\[(HKEY_[^\]]+)\]\s*$", RegexOptions.Multiline | RegexOptions.Compiled);
    private static readonly Regex DisplayNameRx = new("^\"DisplayName\"=\"(.*)\"\\s*$", RegexOptions.Multiline | RegexOptions.Compiled);
    private static readonly Regex InstallLocationRx = new("^\"InstallLocation\"=\"(.*)\"\\s*$", RegexOptions.Multiline | RegexOptions.Compiled);

    public static List<BackupSessionVm> LoadSessions()
    {
        var list = new List<BackupSessionVm>();
        if (!Directory.Exists(Log.BackupDirectory)) return list;
        foreach (var dir in Directory.EnumerateDirectories(Log.BackupDirectory))
        {
            try { list.Add(LoadSession(dir)); }
            catch (Exception ex) { Log.Warn("Backup ilegível em " + dir + ": " + ex.Message); }
        }
        return list.OrderByDescending(s => s.Created).ToList();
    }

    private static BackupSessionVm LoadSession(string dir)
    {
        var manifestFile = Path.Combine(dir, "manifest.json");
        var folderName = Path.GetFileName(dir);
        BackupManifest manifest;
        var legacy = false;
        if (File.Exists(manifestFile))
        {
            manifest = JsonSerializer.Deserialize<BackupManifest>(File.ReadAllText(manifestFile, Encoding.UTF8), JsonOptions) ?? new BackupManifest();
        }
        else
        {
            // backups da versão 1.0: só arquivos .reg soltos
            legacy = true;
            manifest = new BackupManifest { App = folderName.Length > 16 ? folderName[16..] : folderName, Created = ParseFolderDate(folderName) ?? Directory.GetCreationTime(dir) };
            foreach (var reg in Directory.EnumerateFiles(dir, "*.reg"))
            {
                var key = ReadRegKeys(reg).FirstOrDefault() ?? Path.GetFileNameWithoutExtension(reg);
                manifest.Items.Add(new BackupEntry { Kind = BackupKinds.Registry, Target = key, File = Path.GetFileName(reg) });
            }
        }

        var items = new List<BackupItemVm>();
        foreach (var e in manifest.Items)
        {
            var full = e.File.Length > 0 ? Path.Combine(dir, e.File) : "";
            var label = e.Label;
            var hint = "";
            if (e.Kind is BackupKinds.Registry or BackupKinds.Service && full.Length > 0 && File.Exists(full))
            {
                var text = ReadRegText(full);
                var dn = DisplayNameRx.Match(text);
                if (label.Length == 0 && dn.Success) label = dn.Groups[1].Value.Replace("\\\\", "\\") + L.T("  (entrada de desinstalação)");
                var loc = InstallLocationRx.Match(text);
                if (loc.Success)
                {
                    var path = loc.Groups[1].Value.Replace("\\\\", "\\");
                    if (path.Length > 0 && !Directory.Exists(path) && !File.Exists(path)) hint = L.T("A pasta do programa não existe mais: restaurar criaria uma entrada sem programa.");
                }
                if (RegistryPath.Exists(e.Target) && e.Target.Contains("\\Uninstall\\", StringComparison.OrdinalIgnoreCase)) hint = L.T("Já existe no registro.");
            }
            if (e.Kind == BackupKinds.Task && label.Length == 0) label = L.T("Tarefa ") + e.Target;
            items.Add(new BackupItemVm
            {
                Entry = new BackupEntry { Kind = e.Kind, Target = e.Target, File = e.File, Label = label },
                FullFile = full,
                Hint = hint,
                IsSelected = false
            });
        }
        return new BackupSessionVm { Folder = dir, App = manifest.App, Created = manifest.Created, Items = items, IsLegacy = legacy };
    }

    private static DateTime? ParseFolderDate(string folderName)
    {
        if (folderName.Length >= 15 && DateTime.TryParseExact(folderName[..15], "yyyyMMdd-HHmmss", null, System.Globalization.DateTimeStyles.None, out var d)) return d;
        return null;
    }

    public static string ReadRegText(string file)
    {
        var bytes = File.ReadAllBytes(file);
        if (bytes.Length >= 2 && bytes[0] == 0xFF && bytes[1] == 0xFE) return Encoding.Unicode.GetString(bytes, 2, bytes.Length - 2);
        return Encoding.UTF8.GetString(bytes);
    }

    public static List<string> ReadRegKeys(string file)
    {
        try { return KeyLine.Matches(ReadRegText(file)).Select(m => m.Groups[1].Value).ToList(); }
        catch { return []; }
    }

    /// <summary>Restaura um item. Registro e serviço: reg import. Tarefa: schtasks /Create /XML. Lixeira: desfaz a exclusão.</summary>
    public static (bool Ok, string Message) Restore(BackupItemVm item)
    {
        var e = item.Entry;
        try
        {
            switch (e.Kind)
            {
                case BackupKinds.Registry:
                case BackupKinds.Service:
                {
                    if (!File.Exists(item.FullFile)) return (false, L.T("arquivo de backup não encontrado"));
                    var (code, output) = ProcessUtil.Run("reg.exe", "import \"" + item.FullFile + "\"", 60000);
                    if (code != 0) return (false, Clean(output, "reg import retornou " + code));
                    return (true, e.Kind == BackupKinds.Service ? L.T("Restaurado (o serviço volta a funcionar após reiniciar)") : L.T("Restaurado"));
                }
                case BackupKinds.Task:
                {
                    if (!File.Exists(item.FullFile)) return (false, L.T("arquivo de backup não encontrado"));
                    var (code, output) = ProcessUtil.Run("schtasks.exe", "/Create /TN \"" + e.Target + "\" /XML \"" + item.FullFile + "\" /F", 60000);
                    return code == 0 ? (true, L.T("Restaurada")) : (false, Clean(output, "schtasks retornou " + code));
                }
                case BackupKinds.Recycled:
                    return UndeleteFromRecycleBin(e.Target);
                case DriverStoreService.BackupKind:
                    return DriverStoreService.Restore(item.FullFile);
                default:
                    return (false, L.T("este item não tem backup"));
            }
        }
        catch (Exception ex) { return (false, ex.Message); }
    }

    private static string Clean(string output, string fallback)
    {
        var line = output.Split('\n').Select(l => l.Trim()).FirstOrDefault(l => l.Length > 0);
        return line ?? fallback;
    }

    /// <summary>Procura o item na Lixeira pelo caminho original e executa "Restaurar".</summary>
    private static (bool Ok, string Message) UndeleteFromRecycleBin(string originalPath)
    {
        if (File.Exists(originalPath) || Directory.Exists(originalPath)) return (true, L.T("Já está no lugar original"));
        var t = Type.GetTypeFromProgID("Shell.Application");
        if (t is null) return (false, L.T("Shell indisponível"));
        dynamic shell = Activator.CreateInstance(t)!;
        dynamic bin = shell.Namespace(10);
        if (bin is null) return (false, L.T("Lixeira indisponível"));
        var parent = Path.GetDirectoryName(originalPath.TrimEnd('\\')) ?? "";
        var name = Path.GetFileName(originalPath.TrimEnd('\\'));
        foreach (dynamic it in bin.Items())
        {
            string from;
            string itName;
            try
            {
                from = (string)(it.ExtendedProperty("System.Recycle.DeletedFrom") ?? "");
                itName = (string)it.Name;
            }
            catch { continue; }
            if (!from.Equals(parent, StringComparison.OrdinalIgnoreCase)) continue;
            if (!itName.Equals(name, StringComparison.OrdinalIgnoreCase) && !itName.Equals(Path.GetFileNameWithoutExtension(name), StringComparison.OrdinalIgnoreCase)) continue;
            try { it.InvokeVerb("undelete"); } catch (Exception ex) { return (false, ex.Message); }
            for (var i = 0; i < 20 && !File.Exists(originalPath) && !Directory.Exists(originalPath); i++) Thread.Sleep(250);
            return File.Exists(originalPath) || Directory.Exists(originalPath) ? (true, L.T("Restaurado da Lixeira")) : (false, L.T("a Lixeira não confirmou a restauração"));
        }
        return (false, L.T("não está mais na Lixeira"));
    }

    public static void DeleteSession(BackupSessionVm s)
    {
        if (Directory.Exists(s.Folder)) Directory.Delete(s.Folder, true);
    }
}

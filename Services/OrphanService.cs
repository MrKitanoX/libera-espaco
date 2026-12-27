using System.Diagnostics;
using System.Text;
using System.Text.RegularExpressions;
using LiberaEspaco.Infrastructure;
using LiberaEspaco.Models;

namespace LiberaEspaco.Services;

public enum OrphanKind { Folder, EmptyFolder, BrokenShortcut, ShortcutFolder }

public sealed class OrphanItem : ObservableObject, ICheckable
{
    public OrphanKind Kind { get; init; }
    public string Path { get; init; } = "";
    public string Area { get; init; } = "";
    public long Size { get; init; }
    public int FileCount { get; init; }
    public DateTime LastActivity { get; init; }
    public string Reason { get; init; } = "";
    public Confidence Confidence { get; init; }
    /// <summary>Para atalhos: o alvo que não existe mais.</summary>
    public string Target { get; init; } = "";

    private bool _isSelected;
    public bool IsSelected { get => _isSelected; set => Set(ref _isSelected, value); }

    private string _status = "";
    public string Status { get => _status; set => Set(ref _status, value); }

    private bool _failed;
    public bool Failed { get => _failed; set => Set(ref _failed, value); }

    public string Name => System.IO.Path.GetFileName(Path.TrimEnd('\\'));
    public string SizeText => Kind is OrphanKind.BrokenShortcut or OrphanKind.ShortcutFolder ? "" : Size > 0 ? Format.Bytes(Size) : L.T("vazia");
    public string Glyph => Kind == OrphanKind.BrokenShortcut ? "" : "";
    public string KindText => Kind switch
    {
        OrphanKind.EmptyFolder => L.T("Pasta vazia"),
        OrphanKind.BrokenShortcut => L.T("Atalho quebrado"),
        OrphanKind.ShortcutFolder => L.T("Pasta de atalhos quebrados"),
        _ => L.T("Pasta sem programa")
    };
    public string ActivityText => LastActivity == DateTime.MinValue ? "" : L.F("Sem alteração há {0}", FileHit.Age(LastActivity));
    public string Detail => ActivityText.Length > 0 ? ActivityText + " • " + Reason : Reason;
    public string ConfidenceText => Confidence switch
    {
        Confidence.High => L.T("Confiança alta"),
        Confidence.Medium => L.T("Confiança média"),
        _ => L.T("Confiança baixa")
    };
    /// <summary>Tipo, caminho e data, para a dica da linha.</summary>
    public string Hint => KindText + "\n" + Path + "\n" + Reason + (LastActivity == DateTime.MinValue ? "" : "\n" + L.T("Última alteração: ") + LastActivity.ToString("dd/MM/yyyy"));
}

/// <summary>
/// Sobras de desinstalações antigas: pastas em AppData, ProgramData e Program Files que não pertencem a nenhum programa
/// instalado, a nenhum processo, serviço, item de inicialização ou driver, e que não são modificadas há muito tempo.
/// Também encontra atalhos que apontam para programas que não existem mais.
/// </summary>
public sealed class OrphanService
{
    private static readonly string LocalAppData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
    private static readonly string RoamingAppData = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
    private static readonly string LocalLow = System.IO.Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "AppData", "LocalLow");
    private static readonly string ProgramData = Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData);
    private static readonly string ProgramFiles = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles);
    private static readonly string ProgramFilesX86 = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86);
    private static readonly string WindowsDir = Environment.GetFolderPath(Environment.SpecialFolder.Windows);

    /// <summary>Pastas do Windows e de componentes compartilhados que nunca são sobras, mesmo sem programa registrado.</summary>
    private static readonly HashSet<string> SystemFolders = new(StringComparer.OrdinalIgnoreCase)
    {
        "Microsoft", "Packages", "Temp", "Programs", "ConnectedDevicesPlatform", "Comms", "D3DSCache", "CrashDumps", "PeerDistRepub",
        "VirtualStore", "Publishers", "IsolatedStorage", "PlaceholderTileLogoFolder", "assembly", "Application Data", "History",
        "Temporary Internet Files", "Microsoft_Corporation", "Windows", "LiberaEspaco", "Package Cache", "USOShared", "USOPrivate",
        "Common Files", "Windows Defender", "Windows Defender Advanced Threat Protection", "Windows Mail", "Windows Media Player",
        "Windows NT", "Windows Photo Viewer", "Windows Portable Devices", "Windows Security", "Windows Sidebar", "WindowsPowerShell",
        "WindowsApps", "ModifiableWindowsApps", "Internet Explorer", "Microsoft Update Health Tools", "Reference Assemblies", "MSBuild",
        "Microsoft.NET", "dotnet", "Uninstall Information", "Windows Kits", "Microsoft SDKs", "Windows Multimedia Platform",
        "Microsoft Analysis Services", "Microsoft SQL Server", "IIS", "IIS Express", "Desktop", "Documents", "Start Menu", "Templates",
        "regid.1991-06.com.microsoft", "ssh", "SoftwareDistribution", "WindowsHolographicDevices", "Intel", "AMD", "NVIDIA", "NVIDIA Corporation",
        "Realtek", "Dell", "HP", "Lenovo", "ASUS", "Acer", "MSI", "Packages Cache", "boot", "Wfp", "WinGet", "Diagnostics", "DeviceSync",
        "SystemData", "Sync", "Speech", "Spectrum", "MicrosoftEdge", "Edge", "EdgeUpdate", "EdgeWebView", "GameBarPresenceWriter",
        "ToastNotificationManagerCompat", "ElevatedDiagnostics", "VoiceAccess", "Whesvc", "NuGet", "npm", "npm-cache", "pip", "Yarn",
        "EasyAntiCheat", "EasyAntiCheat_EOS", "BattlEye", "Riot Vanguard", "Sentry", "CEF", "fontconfig", "SquirrelTemp", "WebView2",
    };

    /// <summary>Editoras e lançadores de jogos: as pastas podem guardar jogos salvos e configurações de jogos da Steam/Epic.</summary>
    private static readonly string[] GamePublishers =
    [
        "activision", "bungie", "warnerbros", "rockstar", "ubisoft", "electronicarts", "eagames", "bethesda", "cdprojekt", "squareenix",
        "bandainamco", "capcom", "sega", "epicgames", "fortnite", "riotgames", "blizzard", "behaviour", "paradox", "focusent", "thqnordic", "deepsilver",
        "devolver", "respawn", "idsoftware", "remedy", "fromsoftware", "konami", "valve", "unity", "unrealengine", "mojang", "minecraft",
        "gearbox", "codemasters", "frontier", "playstation", "nintendo", "hoyoverse", "mihoyo", "cognosphere", "krafton", "pubg", "wargaming",
    ];

    private static readonly HashSet<string> StopWords = new(StringComparer.OrdinalIgnoreCase)
    {
        "the", "and", "for", "app", "apps", "application", "program", "software", "tool", "tools", "suite", "version", "edition", "update", "updater",
        "installer", "setup", "client", "launcher", "manager", "service", "services", "windows", "microsoft", "inc", "ltd", "llc", "corp", "corporation",
        "gmbh", "ltda", "co", "technologies", "technology", "systems", "limited", "company", "x64", "x86", "64", "32", "bit", "driver", "drivers",
        "runtime", "redistributable", "package", "free", "pro", "plus", "data", "files", "common", "system", "desktop", "studio", "player", "center"
    };

    private readonly int _minAgeDays;
    private readonly IProgress<string>? _progress;
    private readonly CancellationToken _ct;
    private readonly DateTime _cutoff;

    private readonly HashSet<string> _tokens = new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<string> _companies = new(StringComparer.OrdinalIgnoreCase);
    private readonly List<string> _usedPaths = [];
    /// <summary>Horário em que cada entrada de desinstalação foi gravada (aproximadamente o horário da instalação).</summary>
    private readonly List<(DateTime When, string Name)> _installTimes = [];

    private OrphanService(int minAgeDays, IProgress<string>? progress, CancellationToken ct)
    {
        _minAgeDays = minAgeDays;
        _cutoff = DateTime.Now.AddDays(-minAgeDays);
        _progress = progress;
        _ct = ct;
    }

    public static Task<List<OrphanItem>> ScanAsync(int minAgeDays, bool appData, bool programData, bool programFiles, bool shortcuts,
        IProgress<string>? progress, CancellationToken ct)
        => Task.Run(async () =>
        {
            var s = new OrphanService(minAgeDays, progress, ct);
            await s.BuildIndexAsync();
            return s.Scan(appData, programData, programFiles, shortcuts);
        }, ct);

    /// <summary>Diagnóstico: explica por que cada pasta foi (ou não) considerada sobra.</summary>
    public static Task<string> ExplainAsync(IEnumerable<string> dirs, int minAgeDays) => Task.Run(async () =>
    {
        var s = new OrphanService(minAgeDays, null, CancellationToken.None);
        await s.BuildIndexAsync();
        var sb = new StringBuilder();
        foreach (var dir in dirs)
        {
            var name = System.IO.Path.GetFileName(dir.TrimEnd('\\'));
            string verdict;
            if (SystemFolders.Contains(name)) verdict = "pasta do sistema/compartilhada";
            else if (s.OwnedByPath(dir, out var why)) verdict = L.T("caminho ") + why;
            else if (s.OwnedByName(name, out var token)) verdict = L.T("nome casa com \"") + token + "\"";
            else if (s.CreatedWithInstall(dir, out var prog)) verdict = L.T("criada junto com ") + prog;
            else
            {
                var st = Inspect(dir, CancellationToken.None);
                verdict = st.Uncertain ? "não deu para ler tudo (sem permissão ou com links)" : st.Newest > s._cutoff ? L.T("usada recentemente (") + st.Newest.ToString("dd/MM/yyyy") + ")"
                    : s.OwnedByBinaries(st.Binaries, out var b) ? b : "SOBRA";
            }
            sb.AppendLine(dir + " => " + verdict);
        }
        return sb.ToString();
    });

    // ------------------------------------------------------------------------------------------------ índice do que está em uso

    private static string Norm(string s)
    {
        var sb = new StringBuilder(s.Length);
        foreach (var ch in s.ToLowerInvariant()) sb.Append(char.IsLetterOrDigit(ch) ? ch : ' ');
        return Regex.Replace(sb.ToString(), @"\s+", " ").Trim();
    }

    private static string Compact(string s) => Norm(s).Replace(" ", "");

    private void AddName(string name)
    {
        if (string.IsNullOrWhiteSpace(name)) return;
        var cleaned = Regex.Replace(name, @"\([^)]*\)|\[[^\]]*\]|\bv?\d+([._-]\d+)*\b", " ");
        var n = Norm(cleaned);
        if (n.Length < 3) return;
        _tokens.Add(n.Replace(" ", ""));
        foreach (var w in n.Split(' ').Where(w => w.Length >= 4 && !StopWords.Contains(w) && !CommonWords.Contains(w) && !Regex.IsMatch(w, @"^\d+$"))) _words.Add(w);
    }

    /// <summary>Palavras de nome de programa (ex.: "ghost", "discord"): só casam quando aparecem inteiras no nome da pasta.</summary>
    private readonly HashSet<string> _words = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Palavras comuns demais para identificar um programa.</summary>
    private static readonly HashSet<string> CommonWords = new(StringComparer.OrdinalIgnoreCase)
    {
        "cache", "caches", "temp", "logs", "config", "settings", "local", "game", "games", "online", "media", "video", "videos", "audio", "sound",
        "photo", "photos", "image", "images", "editor", "viewer", "cloud", "sync", "assistant", "helper", "store", "home", "lite", "light", "dark",
        "black", "white", "blue", "green", "red", "world", "life", "live", "space", "time", "work", "mail", "chat", "voice", "camera", "screen",
        "share", "shared", "test", "demo", "beta", "alpha", "core", "base", "tool", "kits", "plugin", "plugins", "extension", "addon", "addons",
        "gaming", "studios", "interactive", "entertainment", "digital", "global", "network", "mobile", "smart", "power", "speed", "fast", "easy",
        "simple", "super", "ultra", "mega", "first", "legacy", "edition", "enhanced", "remastered", "closed", "open", "party", "village",
    };

    private void AddCompany(string company)
    {
        if (string.IsNullOrWhiteSpace(company)) return;
        var words = Norm(company).Split(' ').Where(w => w.Length >= 2 && !StopWords.Contains(w)).ToList();
        if (words.Count == 0) return;
        _companies.Add(string.Concat(words));
        if (words[0].Length >= 3) _companies.Add(words[0]);
    }

    private void AddPath(string path)
    {
        if (string.IsNullOrWhiteSpace(path)) return;
        try
        {
            var p = Environment.ExpandEnvironmentVariables(path.Trim().Trim('"'));
            if (!System.IO.Path.IsPathRooted(p)) return;
            p = System.IO.Path.GetFullPath(p).TrimEnd('\\');
            if (File.Exists(p)) p = System.IO.Path.GetDirectoryName(p) ?? p;
            if (p.Length > 3) _usedPaths.Add(p);
        }
        catch { }
    }

    private async Task BuildIndexAsync()
    {
        _progress?.Report(L.T("Lendo os programas instalados…"));
        var programs = InstalledAppsService.GetPrograms();
        foreach (var a in programs)
        {
            AddName(a.Name);
            AddCompany(a.Publisher);
            AddPath(a.InstallLocation);
            var leaf = System.IO.Path.GetFileName(a.InstallLocation.TrimEnd('\\'));
            if (leaf.Length > 0) AddName(leaf);
            foreach (var cmd in new[] { a.UninstallString, a.DisplayIcon })
            {
                var (exe, _) = CommandLine.Split(Environment.ExpandEnvironmentVariables(cmd ?? ""));
                exe = exe.Split(',')[0].Trim('"');
                if (exe.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) && System.IO.Path.IsPathRooted(exe)
                    && !exe.StartsWith(WindowsDir, StringComparison.OrdinalIgnoreCase))
                {
                    AddPath(exe);
                    AddName(System.IO.Path.GetFileNameWithoutExtension(exe));
                }
            }
        }
        _ct.ThrowIfCancellationRequested();

        _progress?.Report(L.T("Lendo componentes ocultos e jogos da Steam e da Epic…"));
        ReadAllUninstallKeys();
        ReadSteamLibraries();
        ReadEpicManifests();
        _ct.ThrowIfCancellationRequested();

        _progress?.Report(L.T("Lendo os apps da Microsoft Store…"));
        foreach (var a in await InstalledAppsService.GetStoreAppsAsync(_ct))
        {
            AddName(a.Name);
            AddCompany(a.Publisher);
            foreach (var part in a.PackageName.Split('.')) if (part.Length >= 4) AddName(part);
        }

        _progress?.Report(L.T("Verificando processos, serviços e itens de inicialização…"));
        foreach (var p in Process.GetProcesses())
        {
            try
            {
                var exe = ProcessUtil.SafeMainModulePath(p);
                if (exe is null) continue;
                AddPath(exe);
                AddName(System.IO.Path.GetFileNameWithoutExtension(exe));
                try { AddCompany(FileVersionInfo.GetVersionInfo(exe).CompanyName ?? ""); } catch { }
            }
            catch { }
            finally { p.Dispose(); }
        }
        using (var svc = RegistryPath.Open(@"HKEY_LOCAL_MACHINE\SYSTEM\CurrentControlSet\Services"))
        {
            foreach (var name in RegistryPath.SafeSubKeyNames(svc))
            {
                using var k = svc!.OpenSubKey(name);
                var image = RegistryPath.ReadString(k, "ImagePath");
                if (image.Length == 0) continue;
                var (exe, _) = CommandLine.Split(Environment.ExpandEnvironmentVariables(image.Replace(@"\??\", "")));
                if (exe.StartsWith(WindowsDir, StringComparison.OrdinalIgnoreCase) || exe.StartsWith(@"\SystemRoot", StringComparison.OrdinalIgnoreCase)) continue;
                AddPath(exe);
            }
        }
        try
        {
            foreach (var i in StartupService.Load())
            {
                AddPath(i.TargetPath);
                AddCompany(i.Publisher);
            }
        }
        catch { }

        _progress?.Report(L.T("Verificando os drivers instalados…"));
        var (code, output) = ProcessUtil.Run("powershell.exe",
            "-NoProfile -NonInteractive -ExecutionPolicy Bypass -Command \"Get-CimInstance Win32_PnPSignedDriver | Select-Object -ExpandProperty DriverProviderName -Unique\"", 90000);
        if (code == 0)
            foreach (var line in output.Split('\n').Select(l => l.Trim()).Where(l => l.Length > 1))
                AddCompany(line);

        Log.Info("Sobras antigas: índice com " + _tokens.Count + " nomes, " + _companies.Count + " fabricantes e " + _usedPaths.Count + " caminhos em uso.");
    }

    [System.Runtime.InteropServices.DllImport("advapi32.dll")]
    private static extern int RegQueryInfoKey(Microsoft.Win32.SafeHandles.SafeRegistryHandle hKey, IntPtr lpClass, IntPtr lpcClass, IntPtr lpReserved,
        IntPtr lpcSubKeys, IntPtr lpcMaxSubKeyLen, IntPtr lpcMaxClassLen, IntPtr lpcValues, IntPtr lpcMaxValueNameLen, IntPtr lpcMaxValueLen,
        IntPtr lpcbSecurityDescriptor, out long lpftLastWriteTime);

    /// <summary>Todas as entradas de desinstalação, inclusive componentes ocultos (SystemComponent), com o horário de gravação.</summary>
    private void ReadAllUninstallKeys()
    {
        string[] roots =
        [
            @"HKEY_LOCAL_MACHINE\SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall",
            @"HKEY_LOCAL_MACHINE\SOFTWARE\WOW6432Node\Microsoft\Windows\CurrentVersion\Uninstall",
            @"HKEY_CURRENT_USER\Software\Microsoft\Windows\CurrentVersion\Uninstall",
        ];
        foreach (var root in roots)
        {
            using var k = RegistryPath.Open(root);
            foreach (var child in RegistryPath.SafeSubKeyNames(k))
            {
                using var ck = k!.OpenSubKey(child);
                if (ck is null) continue;
                var name = RegistryPath.ReadString(ck, "DisplayName");
                AddName(name);
                AddCompany(RegistryPath.ReadString(ck, "Publisher"));
                AddPath(RegistryPath.ReadString(ck, "InstallLocation"));
                try
                {
                    if (RegQueryInfoKey(ck.Handle, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero,
                            IntPtr.Zero, IntPtr.Zero, out var ft) == 0 && ft > 0)
                        _installTimes.Add((DateTime.FromFileTime(ft), name.Length > 0 ? name : child));
                }
                catch { }
            }
        }
    }

    private static readonly Regex VdfPath = new("\"path\"\\s+\"([^\"]+)\"", RegexOptions.Compiled);
    private static readonly Regex AcfName = new("\"name\"\\s+\"([^\"]+)\"", RegexOptions.Compiled);
    private static readonly Regex AcfDir = new("\"installdir\"\\s+\"([^\"]+)\"", RegexOptions.Compiled);

    private void ReadSteamLibraries()
    {
        foreach (var lib in SteamLibraries())
        {
            var apps = System.IO.Path.Combine(lib, "steamapps");
            if (!Directory.Exists(apps)) continue;
            foreach (var acf in SafeFiles(apps, "appmanifest_*.acf"))
            {
                try
                {
                    var text = File.ReadAllText(acf);
                    var name = AcfName.Match(text).Groups[1].Value;
                    var dir = AcfDir.Match(text).Groups[1].Value;
                    AddName(name);
                    AddName(dir);
                    if (dir.Length > 0) AddPath(System.IO.Path.Combine(apps, "common", dir));
                }
                catch { }
            }
        }
    }

    /// <summary>Pasta da Steam, ou "" se não estiver instalada.</summary>
    internal static string SteamFolder()
    {
        using var k = RegistryPath.Open(@"HKEY_CURRENT_USER\Software\Valve\Steam");
        return RegistryPath.ReadString(k, "SteamPath").Replace('/', '\\').TrimEnd('\\');
    }

    /// <summary>Todas as bibliotecas da Steam, em qualquer unidade.</summary>
    internal static List<string> SteamLibraries()
    {
        var steam = SteamFolder();
        if (steam.Length == 0) return [];
        var libs = new List<string> { steam };
        var vdf = System.IO.Path.Combine(steam, "steamapps", "libraryfolders.vdf");
        try
        {
            if (File.Exists(vdf))
                foreach (Match m in VdfPath.Matches(File.ReadAllText(vdf)))
                    libs.Add(m.Groups[1].Value.Replace(@"\\", @"\"));
        }
        catch { }
        return libs.Distinct(StringComparer.OrdinalIgnoreCase).ToList();
    }

    private void ReadEpicManifests()
    {
        var dir = System.IO.Path.Combine(ProgramData, "Epic", "EpicGamesLauncher", "Data", "Manifests");
        foreach (var item in SafeFiles(dir, "*.item"))
        {
            try
            {
                using var doc = System.Text.Json.JsonDocument.Parse(File.ReadAllText(item));
                var r = doc.RootElement;
                string S(string n) => r.TryGetProperty(n, out var v) && v.ValueKind == System.Text.Json.JsonValueKind.String ? v.GetString() ?? "" : "";
                AddName(S("DisplayName"));
                AddName(S("AppName"));
                AddPath(S("InstallLocation"));
            }
            catch { }
        }
    }

    private static IEnumerable<string> SafeFiles(string dir, string pattern)
    {
        try { return Directory.Exists(dir) ? Directory.EnumerateFiles(dir, pattern).ToList() : []; } catch { return []; }
    }

    /// <summary>Pasta criada no mesmo intervalo em que algum programa foi instalado: faz parte dessa instalação.</summary>
    private bool CreatedWithInstall(string dir, out string program)
    {
        program = "";
        DateTime created;
        try { created = Directory.GetCreationTime(dir); } catch { return false; }
        foreach (var (when, name) in _installTimes)
        {
            if (Math.Abs((when - created).TotalMinutes) <= 20) { program = name; return true; }
        }
        return false;
    }

    private static bool LooksLikeGamePublisher(string name)
    {
        var c = Compact(name);
        return GamePublishers.Any(g => c.StartsWith(g, StringComparison.Ordinal) || (g.Length >= 6 && c.Contains(g, StringComparison.Ordinal)));
    }

    // ------------------------------------------------------------------------------------------------ dono da pasta

    private bool OwnedByPath(string dir, out string why)
    {
        why = "";
        foreach (var u in _usedPaths)
        {
            if (u.Equals(dir, StringComparison.OrdinalIgnoreCase) || u.StartsWith(dir + "\\", StringComparison.OrdinalIgnoreCase)
                || dir.StartsWith(u + "\\", StringComparison.OrdinalIgnoreCase))
            {
                why = L.T("em uso por ") + u;
                return true;
            }
        }
        return false;
    }

    private bool OwnedByName(string name) => OwnedByName(name, out _);

    private bool OwnedByName(string name, out string match)
    {
        match = "";
        var c = Compact(name);
        if (c.Length < 3) { match = L.T("(nome curto demais)"); return true; } // não dá para afirmar nada
        if (_tokens.Contains(c) || _companies.Contains(c) || _words.Contains(c)) { match = c; return true; }
        // palavras separadas no nome da pasta ("Ghost Recon Data"): cada uma precisa bater inteira
        foreach (var w in Norm(name).Split(' ').Where(w => w.Length >= 4 && !StopWords.Contains(w) && !CommonWords.Contains(w)))
            if (_words.Contains(w) || _tokens.Contains(w) || _companies.Contains(w)) { match = w; return true; }
        // nome completo de programa dentro do nome da pasta ("DiscordOldCache" contém "discord"), ou o contrário
        foreach (var t in _tokens.Concat(_words))
        {
            if (t.Length >= 6 && c.Contains(t, StringComparison.Ordinal)) { match = t; return true; }
            if (c.Length >= 6 && t.Contains(c, StringComparison.Ordinal)) { match = t; return true; }
        }
        foreach (var co in _companies)
            if (co.Length >= 4 && (c.StartsWith(co, StringComparison.Ordinal) || (c.Length >= 4 && co.StartsWith(c, StringComparison.Ordinal)))) { match = co; return true; }
        return false;
    }

    internal sealed record FolderStats(long Size, int Files, DateTime Newest, List<string> Binaries, bool Truncated, bool HasSaves, bool Uncertain);

    private static readonly Regex SaveDirRx = new(@"^(saved?|savegames?|saved ?games|saves?|savedata|save ?files?|profiles?|userdata|playerprefs)$",
        RegexOptions.IgnoreCase | RegexOptions.Compiled);
    private static readonly Regex SaveFileRx = new(@"\.(sav|save|sl2|savegame|ess|es3|rvdata2?)$|^(player\.log|playerprefs|steam_autocloud\.vdf)$",
        RegexOptions.IgnoreCase | RegexOptions.Compiled);

    internal static FolderStats Inspect(string dir, CancellationToken ct)
    {
        long size = 0;
        var files = 0;
        var newest = DateTime.MinValue;
        var bins = new List<string>();
        var truncated = false;
        var saves = false;
        var uncertain = false;
        try { newest = Directory.GetLastWriteTime(dir); } catch { }
        var stack = new Stack<string>();
        stack.Push(dir);
        while (stack.Count > 0)
        {
            ct.ThrowIfCancellationRequested();
            var d = stack.Pop();
            IEnumerable<FileSystemInfo> entries;
            try { entries = new DirectoryInfo(d).EnumerateFileSystemInfos("*", new EnumerationOptions { IgnoreInaccessible = false, AttributesToSkip = 0 }).ToList(); }
            catch { uncertain = true; continue; } // sem permissão de leitura não é o mesmo que vazia
            foreach (var e in entries)
            {
                if ((e.Attributes & FileAttributes.ReparsePoint) != 0) { uncertain = true; continue; } // aponta para outro lugar: pode estar em uso
                DateTime t;
                try { t = e.LastWriteTime; } catch { t = DateTime.MinValue; }
                if (t > newest && t < DateTime.Now.AddDays(1)) newest = t;
                if (e is DirectoryInfo sub)
                {
                    if (SaveDirRx.IsMatch(sub.Name)) saves = true;
                    stack.Push(sub.FullName);
                    continue;
                }
                if (e is not FileInfo f) continue;
                if (!saves && SaveFileRx.IsMatch(f.Name)) saves = true;
                files++;
                try { size += f.Length; } catch { }
                var ext = f.Extension;
                if (bins.Count < 30 && (ext.Equals(".exe", StringComparison.OrdinalIgnoreCase) || ext.Equals(".dll", StringComparison.OrdinalIgnoreCase)))
                    bins.Add(f.FullName);
                if (files > 50000) { truncated = true; stack.Clear(); break; }
            }
        }
        return new FolderStats(size, files, newest, bins, truncated, saves, uncertain);
    }

    private bool OwnedByBinaries(List<string> bins, out string why)
    {
        why = "";
        foreach (var b in bins)
        {
            string company;
            try { company = FileVersionInfo.GetVersionInfo(b).CompanyName ?? ""; } catch { continue; }
            if (company.Length == 0) continue;
            if (company.Contains("Microsoft", StringComparison.OrdinalIgnoreCase)) { why = "componente da Microsoft"; return true; }
            var words = Norm(company).Split(' ').Where(w => w.Length >= 2 && !StopWords.Contains(w)).ToList();
            if (words.Count == 0) continue;
            if (_companies.Contains(string.Concat(words)) || (words[0].Length >= 3 && _companies.Contains(words[0]))) { why = "arquivos de " + company + ", fabricante presente no PC"; return true; }
        }
        return false;
    }

    // ------------------------------------------------------------------------------------------------ varredura

    private List<OrphanItem> Scan(bool appData, bool programData, bool programFiles, bool shortcuts)
    {
        var result = new List<OrphanItem>();
        var roots = new List<(string Path, string Area)>();
        if (appData)
        {
            roots.Add((LocalAppData, L.T("AppData Local")));
            roots.Add((RoamingAppData, L.T("AppData Roaming")));
            roots.Add((LocalLow, L.T("AppData LocalLow")));
            roots.Add((System.IO.Path.Combine(LocalAppData, "Programs"), "AppData Local\\Programs"));
        }
        if (programData) roots.Add((ProgramData, "ProgramData"));
        if (programFiles)
        {
            roots.Add((ProgramFiles, "Program Files"));
            if (!ProgramFilesX86.Equals(ProgramFiles, StringComparison.OrdinalIgnoreCase)) roots.Add((ProgramFilesX86, "Program Files (x86)"));
        }

        foreach (var (root, area) in roots)
        {
            if (!Directory.Exists(root)) continue;
            _progress?.Report(L.T("Procurando em ") + area + "…");
            List<string> dirs;
            try { dirs = Directory.EnumerateDirectories(root).ToList(); } catch { continue; }
            foreach (var dir in dirs)
            {
                _ct.ThrowIfCancellationRequested();
                var name = System.IO.Path.GetFileName(dir);
                try { if ((new DirectoryInfo(dir).Attributes & FileAttributes.ReparsePoint) != 0) continue; } catch { continue; }
                if (SystemFolders.Contains(name) || name.StartsWith('.') || name.StartsWith('$')) continue;
                if (DiskService.IsProtectedForDelete(dir)) continue;
                if (OwnedByPath(dir, out _)) continue;
                if (OwnedByName(name)) continue;
                if (CreatedWithInstall(dir, out _)) continue;

                var stats = Inspect(dir, _ct);
                if (stats.Uncertain) continue; // parte do conteúdo não pôde ser lida
                if (stats.Truncated) continue; // grande demais para afirmar que está sem uso
                if (stats.Newest > _cutoff) continue; // usado recentemente
                if (OwnedByBinaries(stats.Binaries, out _)) continue;

                var isGuid = Regex.IsMatch(name, @"^\{?[0-9A-Fa-f]{8}-[0-9A-Fa-f]{4}-[0-9A-Fa-f]{4}-[0-9A-Fa-f]{4}-[0-9A-Fa-f]{12}\}?$");
                var gameLike = stats.HasSaves || area.Contains("LocalLow") || LooksLikeGamePublisher(name);
                Confidence conf;
                string reason;
                if (stats.Files == 0)
                {
                    conf = Confidence.High;
                    reason = L.T("Pasta vazia, sem programa correspondente");
                }
                else if (gameLike)
                {
                    conf = Confidence.Low;
                    reason = stats.HasSaves
                        ? L.T("Parece conter jogos salvos ou perfis: confira antes de apagar")
                        : L.T("Pode ser de um jogo (Steam, Epic e outros lançadores não registram os jogos no Windows)");
                }
                else if (area.StartsWith("Program Files", StringComparison.Ordinal) && stats.Binaries.Count > 0)
                {
                    conf = Confidence.Low;
                    reason = L.T("Contém programas sem entrada de desinstalação: pode ser componente de outro software");
                }
                else if (isGuid)
                {
                    conf = Confidence.Low;
                    reason = L.T("Pasta com nome de código (GUID): não dá para saber de qual programa é");
                }
                else
                {
                    conf = stats.Newest < DateTime.Now.AddDays(-Math.Max(365, _minAgeDays)) ? Confidence.Medium : Confidence.Low;
                    reason = L.T("Nenhum programa instalado, processo, serviço ou driver usa esta pasta");
                }
                result.Add(new OrphanItem
                {
                    Kind = stats.Files == 0 ? OrphanKind.EmptyFolder : OrphanKind.Folder,
                    Path = dir, Area = area, Size = stats.Size, FileCount = stats.Files, LastActivity = stats.Newest,
                    Reason = reason, Confidence = conf, IsSelected = conf != Confidence.Low
                });
            }
        }

        if (shortcuts) result.AddRange(GroupStartMenuFolders(BrokenShortcuts().ToList()));
        return result.Where(r => !ExclusionService.IsExcluded(r.Path)).OrderBy(r => r.Area).ThenByDescending(r => r.Size).ToList();
    }

    /// <summary>Pasta do Menu Iniciar que só tem atalhos quebrados: oferece a pasta inteira em vez de deixá-la vazia.</summary>
    private static IEnumerable<OrphanItem> GroupStartMenuFolders(List<OrphanItem> broken)
    {
        var menuRoots = new[] { Environment.GetFolderPath(Environment.SpecialFolder.Programs), Environment.GetFolderPath(Environment.SpecialFolder.CommonPrograms) }
            .Where(r => r.Length > 0).Select(r => r.TrimEnd('\\')).ToList();
        // pastas do próprio Windows dentro do Menu Iniciar: os atalhos podem sair, a pasta não
        var special = new[] { Environment.SpecialFolder.Startup, Environment.SpecialFolder.CommonStartup, Environment.SpecialFolder.AdminTools, Environment.SpecialFolder.CommonAdminTools }
            .Select(Environment.GetFolderPath).Where(r => r.Length > 0).Select(r => r.TrimEnd('\\')).ToList();
        var handled = new HashSet<OrphanItem>();
        foreach (var g in broken.GroupBy(b => System.IO.Path.GetDirectoryName(b.Path) ?? ""))
        {
            var dir = g.Key.TrimEnd('\\');
            if (special.Contains(dir, StringComparer.OrdinalIgnoreCase)) continue;
            if (!menuRoots.Any(r => dir.StartsWith(r + "\\", StringComparison.OrdinalIgnoreCase))) continue;
            List<string> entries;
            try { entries = Directory.EnumerateFileSystemEntries(dir).Where(e => !System.IO.Path.GetFileName(e).Equals("desktop.ini", StringComparison.OrdinalIgnoreCase)).ToList(); }
            catch { continue; }
            if (entries.Count != g.Count()) continue; // há outras coisas na pasta
            foreach (var b in g) handled.Add(b);
            yield return new OrphanItem
            {
                Kind = OrphanKind.ShortcutFolder, Path = dir, Area = L.T("Atalhos"), LastActivity = g.Max(b => b.LastActivity),
                Reason = L.T("Pasta do Menu Iniciar só com atalhos quebrados (") + string.Join(", ", g.Select(b => System.IO.Path.GetFileNameWithoutExtension(b.Path))) + ")",
                Confidence = Confidence.High, IsSelected = true
            };
        }
        foreach (var b in broken.Where(b => !handled.Contains(b))) yield return b;
    }

    private IEnumerable<OrphanItem> BrokenShortcuts()
    {
        _progress?.Report(L.T("Procurando atalhos quebrados…"));
        dynamic? shell = null;
        try { var t = Type.GetTypeFromProgID("WScript.Shell"); if (t is not null) shell = Activator.CreateInstance(t); } catch { }
        if (shell is null) yield break;

        var roots = new (string Path, string Area, bool Recursive)[]
        {
            (Environment.GetFolderPath(Environment.SpecialFolder.Desktop), L.T("Atalhos"), false),
            (Environment.GetFolderPath(Environment.SpecialFolder.CommonDesktopDirectory), L.T("Atalhos"), false),
            (Environment.GetFolderPath(Environment.SpecialFolder.Programs), L.T("Atalhos"), true),
            (Environment.GetFolderPath(Environment.SpecialFolder.CommonPrograms), L.T("Atalhos"), true),
            // a pasta Inicializar fica dentro de Programas: já entra na busca acima
        };
        var fixedRoots = DriveInfo.GetDrives().Where(d => d.DriveType == DriveType.Fixed && d.IsReady).Select(d => d.RootDirectory.FullName).ToList();
        foreach (var (root, area, recursive) in roots)
        {
            if (string.IsNullOrEmpty(root) || !Directory.Exists(root)) continue;
            IEnumerable<string> files;
            try { files = Directory.EnumerateFiles(root, "*.lnk", new EnumerationOptions { RecurseSubdirectories = recursive, IgnoreInaccessible = true, AttributesToSkip = recursive ? FileAttributes.ReparsePoint : 0 }).ToList(); }
            catch { continue; }
            foreach (var lnk in files)
            {
                _ct.ThrowIfCancellationRequested();
                string target;
                try { target = (string)shell.CreateShortcut(lnk).TargetPath ?? ""; } catch { continue; }
                if (target.Length < 4 || !System.IO.Path.IsPathRooted(target) || target.StartsWith(@"\\")) continue;
                // só unidades fixas presentes: um pendrive desconectado não torna o atalho "quebrado"
                if (!fixedRoots.Any(r => target.StartsWith(r, StringComparison.OrdinalIgnoreCase))) continue;
                if (File.Exists(target) || Directory.Exists(target)) continue;
                DateTime t;
                try { t = File.GetLastWriteTime(lnk); } catch { t = DateTime.MinValue; }
                yield return new OrphanItem
                {
                    Kind = OrphanKind.BrokenShortcut, Path = lnk, Area = area, Target = target, LastActivity = t,
                    Reason = L.T("Aponta para ") + target + L.T(", que não existe mais"), Confidence = Confidence.High, IsSelected = true
                };
            }
        }
    }
}

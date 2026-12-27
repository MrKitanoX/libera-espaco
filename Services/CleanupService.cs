using System.Diagnostics;
using System.Runtime.InteropServices;
using LiberaEspaco.Infrastructure;
using LiberaEspaco.Models;
using LiberaEspaco.Native;

namespace LiberaEspaco.Services;

/// <summary>Um alvo de limpeza: pasta cujo conteúdo é apagado (ou arquivos por padrão).</summary>
public sealed record CleanTarget(string Path, string Pattern = "*", bool Recursive = true, double MinAgeHours = 0, bool DeleteRoot = false);

public enum CleanupKind { Files, RecycleBin, WindowsUpdate, DeliveryOptimization, ComponentStore, RestorePoints, ElevatedFolders }

public sealed class CleanupCategory : ObservableObject
{
    public string Id { get; init; } = "";
    private readonly string _group = "";
    public string Group { get => _group; init => _group = L.T(value); }
    private readonly string _name = "", _description = "", _warning = "";
    public string Name { get => _name; init => _name = L.T(value); }
    public string Description { get => _description; init => _description = L.T(value); }
    public string Glyph { get; init; } = "\uE74D";
    public bool DefaultSelected { get; init; } = true;
    public bool RequiresAdmin { get; init; }
    public CleanupKind Kind { get; init; } = CleanupKind.Files;
    public List<CleanTarget> Targets { get; init; } = [];
    /// <summary>Aviso extra mostrado na confirmação.</summary>
    public string Warning { get => _warning; init => _warning = L.T(value); }
    /// <summary>Processos que precisam estar fechados para limpar tudo (ex.: navegadores).</summary>
    public string[] ProcessNames { get; init; } = [];
    /// <summary>O tamanho só é conhecido depois da limpeza (DISM).</summary>
    public bool SizeUnknown { get; init; }

    private bool _isSelected;
    public bool IsSelected { get => _isSelected; set => Set(ref _isSelected, value); }

    private long _sizeBytes;
    public long SizeBytes { get => _sizeBytes; set { if (Set(ref _sizeBytes, value)) OnPropertyChanged(nameof(SizeText)); } }

    private int _fileCount;
    public int FileCount { get => _fileCount; set { if (Set(ref _fileCount, value)) OnPropertyChanged(nameof(SizeText)); } }

    private bool _isScanning;
    public bool IsScanning { get => _isScanning; set { if (Set(ref _isScanning, value)) OnPropertyChanged(nameof(SizeText)); } }

    private string _countLabel = "";
    /// <summary>Texto alternativo da contagem (ex.: "3 pontos de restauração").</summary>
    public string CountLabel { get => _countLabel; set { if (Set(ref _countLabel, value)) OnPropertyChanged(nameof(SizeText)); } }

    private string _status = "";
    public string Status { get => _status; set => Set(ref _status, value); }

    private bool _failed;
    public bool Failed { get => _failed; set => Set(ref _failed, value); }

    public bool IsAvailable => !RequiresAdmin || ViewModels.MainViewModel.IsElevated;
    public string SizeText
    {
        get
        {
            if (IsScanning) return L.T("analisando…");
            if (SizeUnknown) return L.T("calculado ao limpar");
            if (CountLabel.Length > 0) return (SizeBytes > 0 ? Format.Bytes(SizeBytes) + " • " : "") + CountLabel;
            if (SizeBytes == 0 && FileCount == 0) return L.T("vazio");
            return Format.Bytes(SizeBytes) + (FileCount > 0 ? " • " + FileCount + (FileCount == 1 ? L.T(" arquivo") : L.T(" arquivos")) : "");
        }
    }
}

public sealed class CleanupResult
{
    public long BytesFreed { get; set; }
    public int FilesDeleted { get; set; }
    public int FilesSkipped { get; set; }
}

public static class CleanupService
{
    private static readonly string LocalAppData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
    private static readonly string RoamingAppData = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
    private static readonly string LocalLow = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "AppData", "LocalLow");
    private static readonly string ProgramData = Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData);
    private static readonly string WindowsDir = Environment.GetFolderPath(Environment.SpecialFolder.Windows);
    private static readonly string UserProfile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
    private static readonly string SystemDrive = Path.GetPathRoot(WindowsDir) ?? @"C:\";

    public const string GroupTemp = "Arquivos temporários";
    public const string GroupBrowsers = "Navegadores";
    public const string GroupPrivacy = "Privacidade dos navegadores";
    public const string GroupApps = "Aplicativos";
    public const string GroupSystem = "Sistema";
    public const string GroupWindows = "Componentes do Windows";

    private static readonly string[] BrowserProcesses = ["chrome", "msedge", "brave", "opera", "vivaldi", "firefox"];

    public static List<CleanupCategory> BuildCategories()
    {
        var profiles = BrowserProfiles();
        var list = new List<CleanupCategory>
        {
            // ---------------------------------------------------------------- temporários
            new()
            {
                Id = "user-temp", Group = GroupTemp, Name = "Arquivos temporários do usuário", Glyph = "\uE8B7",
                Description = "%TEMP%: sobras de instaladores, extrações e programas. Arquivos criados na última hora são preservados.",
                Targets = [new CleanTarget(Path.GetTempPath().TrimEnd('\\'), MinAgeHours: 1)]
            },
            new()
            {
                Id = "win-temp", Group = GroupTemp, Name = "Arquivos temporários do Windows", Glyph = "\uE770", RequiresAdmin = true,
                Description = @"C:\Windows\Temp: temporários do sistema e de serviços.",
                Targets = [new CleanTarget(Path.Combine(WindowsDir, "Temp"), MinAgeHours: 1)]
            },
            new()
            {
                Id = "logs", Group = GroupTemp, Name = "Logs antigos de instaladores", Glyph = "\uE9D9",
                Description = "Logs .log soltos em %TEMP% e logs do Windows Installer com mais de 7 dias.",
                Targets =
                [
                    new CleanTarget(Path.GetTempPath().TrimEnd('\\'), "*.log", Recursive: false, MinAgeHours: 24 * 7),
                    new CleanTarget(Path.GetTempPath().TrimEnd('\\'), "MSI*.LOG", Recursive: false, MinAgeHours: 24 * 7),
                    new CleanTarget(Path.GetTempPath().TrimEnd('\\'), "dd_*.log", Recursive: false, MinAgeHours: 24 * 7),
                ]
            },

            // ---------------------------------------------------------------- navegadores
            new()
            {
                Id = "browsers", Group = GroupBrowsers, Name = "Cache de navegadores", Glyph = "\uE774", ProcessNames = BrowserProcesses,
                Description = "Chrome, Edge, Brave, Opera, Vivaldi e Firefox. Não apaga senhas, histórico nem favoritos.",
                Targets = BrowserCacheTargets(profiles)
            },
            new()
            {
                Id = "inetcache", Group = GroupBrowsers, Name = "Cache de Internet do Windows", Glyph = "\uE701",
                Description = "INetCache e WebCache usados por componentes do sistema (Explorer, apps antigos).",
                Targets =
                [
                    new CleanTarget(Path.Combine(LocalAppData, "Microsoft", "Windows", "INetCache")),
                    new CleanTarget(Path.Combine(LocalAppData, "Microsoft", "Windows", "INetCookies", "Low")),
                ]
            },

            // ---------------------------------------------------------------- privacidade (desmarcados)
            new()
            {
                Id = "browser-history", Group = GroupPrivacy, Name = "Histórico de navegação", Glyph = "\uE81C", DefaultSelected = false, ProcessNames = BrowserProcesses,
                Description = "Sites visitados, sugestões da barra de endereço e páginas mais visitadas (Chrome, Edge, Brave, Opera, Vivaldi). No Firefox o histórico fica no mesmo arquivo dos favoritos e não é apagado.",
                Warning = "O histórico de navegação será apagado.",
                Targets = PrivacyTargets(profiles, "History", "History-journal", "Visited Links", "Top Sites", "Top Sites-journal", "Shortcuts", "Shortcuts-journal",
                    "Network Action Predictor", "Network Action Predictor-journal")
            },
            new()
            {
                Id = "browser-cookies", Group = GroupPrivacy, Name = "Cookies", Glyph = "\uE72E", DefaultSelected = false, ProcessNames = BrowserProcesses,
                Description = "Cookies de todos os navegadores. Você será desconectado dos sites (e-mail, redes sociais, lojas).",
                Warning = "Os cookies serão apagados: você precisará entrar de novo nos sites.",
                Targets = PrivacyTargets(profiles, "Network\\Cookies", "Network\\Cookies-journal", "Cookies", "Cookies-journal", "cookies.sqlite", "cookies.sqlite-wal", "cookies.sqlite-shm")
            },
            new()
            {
                Id = "browser-forms", Group = GroupPrivacy, Name = "Dados de formulário (preenchimento automático)", Glyph = "\uE70F", DefaultSelected = false, ProcessNames = BrowserProcesses,
                Description = "Textos digitados em formulários. Nos navegadores Chromium isso inclui endereços e cartões salvos no navegador e mecanismos de pesquisa personalizados. Senhas não são apagadas.",
                Warning = "Os dados de preenchimento automático serão apagados, incluindo endereços e cartões salvos no navegador.",
                Targets = PrivacyTargets(profiles, "Web Data", "Web Data-journal", "formhistory.sqlite", "formhistory.sqlite-wal")
            },

            // ---------------------------------------------------------------- aplicativos
            new()
            {
                Id = "apps", Group = GroupApps, Name = "Cache de aplicativos", Glyph = "\uE7FC",
                Description = "Discord, Spotify, Steam (páginas web), Teams, Slack, WhatsApp, Telegram, Epic Games. Os apps recriam o cache ao abrir.",
                Targets = AppCacheTargets()
            },
            new()
            {
                Id = "shaders", Group = GroupApps, Name = "Cache de shaders (GPU)", Glyph = "\uE7F4", DefaultSelected = false,
                Description = "DirectX, NVIDIA e AMD. Libera bastante espaço, mas os jogos recompilam os shaders (engasgos nas primeiras partidas).",
                Warning = "O cache de shaders será apagado: jogos podem engasgar nas primeiras partidas.",
                Targets =
                [
                    new CleanTarget(Path.Combine(LocalAppData, "D3DSCache")),
                    new CleanTarget(Path.Combine(LocalAppData, "NVIDIA", "DXCache")),
                    new CleanTarget(Path.Combine(LocalAppData, "NVIDIA", "GLCache")),
                    new CleanTarget(Path.Combine(LocalLow, "NVIDIA", "PerDriverVersion", "DXCache")),
                    new CleanTarget(Path.Combine(ProgramData, "NVIDIA Corporation", "NV_Cache")),
                    new CleanTarget(Path.Combine(LocalAppData, "AMD", "DxCache")),
                    new CleanTarget(Path.Combine(LocalAppData, "AMD", "DxcCache")),
                    new CleanTarget(Path.Combine(LocalAppData, "AMD", "GLCache")),
                    new CleanTarget(Path.Combine(LocalAppData, "AMD", "VkCache")),
                ]
            },
            new()
            {
                Id = "devtools", Group = GroupApps, Name = "Cache de ferramentas de desenvolvimento", Glyph = "\uE943", DefaultSelected = false,
                Description = "npm, pip, NuGet (http-cache), Yarn, Composer e Gradle. Os pacotes são baixados de novo quando necessário.",
                Targets =
                [
                    new CleanTarget(Path.Combine(LocalAppData, "npm-cache")),
                    new CleanTarget(Path.Combine(LocalAppData, "pip", "cache")),
                    new CleanTarget(Path.Combine(LocalAppData, "NuGet", "v3-cache")),
                    new CleanTarget(Path.Combine(LocalAppData, "NuGet", "http-cache")),
                    new CleanTarget(Path.Combine(LocalAppData, "Yarn", "Cache")),
                    new CleanTarget(Path.Combine(LocalAppData, "Composer", "files")),
                    new CleanTarget(Path.Combine(UserProfile, ".gradle", "caches")),
                ]
            },

            // ---------------------------------------------------------------- sistema
            new()
            {
                Id = "thumbs", Group = GroupSystem, Name = "Cache de miniaturas e ícones", Glyph = "\uEB9F",
                Description = "thumbcache_*.db e iconcache_*.db do Explorer. O Windows recria conforme você navega nas pastas.",
                Targets =
                [
                    new CleanTarget(Path.Combine(LocalAppData, "Microsoft", "Windows", "Explorer"), "thumbcache_*.db", Recursive: false),
                    new CleanTarget(Path.Combine(LocalAppData, "Microsoft", "Windows", "Explorer"), "iconcache_*.db", Recursive: false),
                ]
            },
            new()
            {
                Id = "wer", Group = GroupSystem, Name = "Relatórios de erro e despejos de memória", Glyph = "\uE7BA",
                Description = "Relatórios de erro do Windows (WER) e CrashDumps de aplicativos.",
                Targets =
                [
                    new CleanTarget(Path.Combine(LocalAppData, "Microsoft", "Windows", "WER")),
                    new CleanTarget(Path.Combine(LocalAppData, "CrashDumps")),
                    new CleanTarget(Path.Combine(ProgramData, "Microsoft", "Windows", "WER", "ReportQueue")),
                    new CleanTarget(Path.Combine(ProgramData, "Microsoft", "Windows", "WER", "ReportArchive")),
                    new CleanTarget(Path.Combine(ProgramData, "Microsoft", "Windows", "WER", "Temp")),
                ]
            },
            new()
            {
                Id = "minidump", Group = GroupSystem, Name = "Despejos de tela azul (Minidump)", Glyph = "\uE7BA", RequiresAdmin = true, DefaultSelected = false,
                Description = @"C:\Windows\Minidump e MEMORY.DMP: úteis só para diagnosticar travamentos antigos.",
                Targets =
                [
                    new CleanTarget(Path.Combine(WindowsDir, "Minidump")),
                    new CleanTarget(WindowsDir, "MEMORY.DMP", Recursive: false),
                ]
            },
            new()
            {
                Id = "recycle", Group = GroupSystem, Name = "Lixeira", Glyph = "\uE74D", DefaultSelected = false, Kind = CleanupKind.RecycleBin,
                Description = "Esvazia a Lixeira de todas as unidades. Não dá para recuperar depois.",
                Warning = "A Lixeira será esvaziada e os itens não poderão ser recuperados.",
            },

            // ---------------------------------------------------------------- componentes do Windows (administrador)
            new()
            {
                Id = "wu", Group = GroupWindows, Name = "Cache do Windows Update", Glyph = "\uE777", RequiresAdmin = true, DefaultSelected = false, Kind = CleanupKind.WindowsUpdate,
                Description = @"C:\Windows\SoftwareDistribution\Download: pacotes de atualização já instalados. O serviço Windows Update é parado e reiniciado.",
                Warning = "O serviço Windows Update será parado e reiniciado durante a limpeza.",
                Targets = [new CleanTarget(Path.Combine(WindowsDir, "SoftwareDistribution", "Download"))]
            },
            new()
            {
                Id = "delivery", Group = GroupWindows, Name = "Cache de Otimização de Entrega", Glyph = "\uE896", RequiresAdmin = true, Kind = CleanupKind.DeliveryOptimization,
                Description = "Atualizações que o Windows guarda para compartilhar com outros PCs. É apagado pelo próprio Windows (Delete-DeliveryOptimizationCache).",
                Targets =
                [
                    new CleanTarget(Path.Combine(WindowsDir, "ServiceProfiles", "NetworkService", "AppData", "Local", "Microsoft", "Windows", "DeliveryOptimization", "Cache")),
                    new CleanTarget(Path.Combine(WindowsDir, "SoftwareDistribution", "DeliveryOptimization")),
                ]
            },
            new()
            {
                Id = "win-old", Group = GroupWindows, Name = "Instalação anterior do Windows (Windows.old)", Glyph = "\uE7EF", RequiresAdmin = true, DefaultSelected = false, Kind = CleanupKind.ElevatedFolders,
                Description = @"Windows.old, $Windows.~BT e $Windows.~WS: sobras de uma atualização de versão. Depois de apagar, não é mais possível voltar para a versão anterior do Windows.",
                Warning = "A instalação anterior do Windows será apagada: não será mais possível voltar para a versão anterior.",
                Targets =
                [
                    new CleanTarget(Path.Combine(SystemDrive, "Windows.old"), DeleteRoot: true),
                    new CleanTarget(Path.Combine(SystemDrive, "$Windows.~BT"), DeleteRoot: true),
                    new CleanTarget(Path.Combine(SystemDrive, "$Windows.~WS"), DeleteRoot: true),
                ]
            },
            new()
            {
                Id = "winsxs", Group = GroupWindows, Name = "Limpeza do repositório de componentes (WinSxS)", Glyph = "\uE74C", RequiresAdmin = true, DefaultSelected = false,
                Kind = CleanupKind.ComponentStore, SizeUnknown = true,
                Description = "Remove versões antigas de componentes substituídas por atualizações (DISM /StartComponentCleanup). Pode levar vários minutos. Atualizações instaladas continuam podendo ser desinstaladas.",
                Warning = "A limpeza do WinSxS pelo DISM pode levar de 5 a 30 minutos.",
            },
            new()
            {
                Id = "restore-points", Group = GroupWindows, Name = "Pontos de restauração antigos", Glyph = "\uE81C", RequiresAdmin = true, DefaultSelected = false, Kind = CleanupKind.RestorePoints,
                Description = "Apaga todos os pontos de restauração, exceto o mais recente.",
                Warning = "Os pontos de restauração antigos serão apagados (o mais recente é mantido).",
            },
            new()
            {
                Id = "win-logs", Group = GroupWindows, Name = "Logs do sistema", Glyph = "\uE9D9", RequiresAdmin = true,
                Description = @"Logs do CBS, DISM e da instalação do Windows (C:\Windows\Logs, Panther) com mais de 14 dias.",
                Targets =
                [
                    new CleanTarget(Path.Combine(WindowsDir, "Logs", "CBS"), MinAgeHours: 24 * 14),
                    new CleanTarget(Path.Combine(WindowsDir, "Logs", "DISM"), MinAgeHours: 24 * 14),
                    new CleanTarget(Path.Combine(WindowsDir, "Logs", "MoSetup"), MinAgeHours: 24 * 14),
                    new CleanTarget(Path.Combine(WindowsDir, "Panther"), "*.log", MinAgeHours: 24 * 14),
                ]
            },
        };
        foreach (var c in list) c.IsSelected = c.DefaultSelected && c.IsAvailable;
        return list;
    }

    // ------------------------------------------------------------------------------------------------ perfis de navegador

    private sealed record BrowserProfile(string Browser, string Dir, bool IsFirefox, string Root);

    private static List<BrowserProfile> BrowserProfiles()
    {
        var result = new List<BrowserProfile>();
        var chromium = new (string Root, string Name)[]
        {
            (Path.Combine(LocalAppData, "Google", "Chrome", "User Data"), "Chrome"),
            (Path.Combine(LocalAppData, "Google", "Chrome Beta", "User Data"), "Chrome Beta"),
            (Path.Combine(LocalAppData, "Microsoft", "Edge", "User Data"), "Edge"),
            (Path.Combine(LocalAppData, "BraveSoftware", "Brave-Browser", "User Data"), "Brave"),
            (Path.Combine(LocalAppData, "Vivaldi", "User Data"), "Vivaldi"),
            (Path.Combine(RoamingAppData, "Opera Software", "Opera Stable"), "Opera"),
            (Path.Combine(RoamingAppData, "Opera Software", "Opera GX Stable"), "Opera GX"),
            (Path.Combine(LocalAppData, "Chromium", "User Data"), "Chromium"),
        };
        foreach (var (root, name) in chromium)
        {
            if (!Directory.Exists(root)) continue;
            var profiles = new List<string>();
            try
            {
                profiles.AddRange(Directory.EnumerateDirectories(root).Where(d =>
                {
                    var n = Path.GetFileName(d);
                    return n.Equals("Default", StringComparison.OrdinalIgnoreCase) || n.StartsWith("Profile ", StringComparison.OrdinalIgnoreCase) || n.Equals("Guest Profile", StringComparison.OrdinalIgnoreCase);
                }));
            }
            catch { }
            if (profiles.Count == 0) profiles.Add(root); // Opera usa a raiz como perfil
            foreach (var p in profiles) result.Add(new BrowserProfile(name, p, false, root));
        }

        var firefox = Path.Combine(LocalAppData, "Mozilla", "Firefox", "Profiles");
        var firefoxRoaming = Path.Combine(RoamingAppData, "Mozilla", "Firefox", "Profiles");
        if (Directory.Exists(firefoxRoaming))
        {
            try
            {
                foreach (var p in Directory.EnumerateDirectories(firefoxRoaming))
                    result.Add(new BrowserProfile("Firefox", p, true, Path.Combine(firefox, Path.GetFileName(p))));
            }
            catch { }
        }
        return result;
    }

    private static List<CleanTarget> BrowserCacheTargets(List<BrowserProfile> profiles)
    {
        var targets = new List<CleanTarget>();
        foreach (var p in profiles)
        {
            if (p.IsFirefox)
            {
                // cache do Firefox fica em Local; o perfil (Roaming) guarda só o resto
                foreach (var sub in new[] { "cache2", "startupCache", "shader-cache", "thumbnails" })
                    targets.Add(new CleanTarget(Path.Combine(p.Root, sub)));
                continue;
            }
            foreach (var sub in new[] { "Cache", "Code Cache", "GPUCache", "Service Worker\\CacheStorage", "Service Worker\\ScriptCache", "DawnCache", "DawnGraphiteCache", "DawnWebGPUCache", "GrShaderCache", "ShaderCache", "Media Cache" })
                targets.Add(new CleanTarget(Path.Combine(p.Dir, sub)));
        }
        foreach (var root in profiles.Where(p => !p.IsFirefox).Select(p => p.Root).Distinct(StringComparer.OrdinalIgnoreCase))
            foreach (var sub in new[] { "ShaderCache", "GrShaderCache", "GraphiteDawnCache" })
                targets.Add(new CleanTarget(Path.Combine(root, sub)));
        return targets;
    }

    /// <summary>Arquivos específicos em cada perfil (cookies, histórico…). Caminhos com "\" são relativos ao perfil.</summary>
    private static List<CleanTarget> PrivacyTargets(List<BrowserProfile> profiles, params string[] files)
    {
        var targets = new List<CleanTarget>();
        foreach (var p in profiles)
        {
            foreach (var f in files)
            {
                var isFirefoxFile = f.EndsWith(".sqlite", StringComparison.OrdinalIgnoreCase) || f.Contains(".sqlite-", StringComparison.OrdinalIgnoreCase);
                if (isFirefoxFile != p.IsFirefox) continue;
                var full = Path.Combine(p.Dir, f);
                targets.Add(new CleanTarget(Path.GetDirectoryName(full)!, Path.GetFileName(full), Recursive: false));
            }
        }
        return targets;
    }

    private static List<CleanTarget> AppCacheTargets()
    {
        var t = new List<CleanTarget>();
        foreach (var app in new[] { "discord", "discordcanary", "discordptb", "Code", "Slack", "Teams", "Notion", "Figma", "Postman", "obsidian" })
            foreach (var sub in new[] { "Cache", "Code Cache", "GPUCache", "DawnCache", "DawnGraphiteCache", "DawnWebGPUCache" })
                t.Add(new CleanTarget(Path.Combine(RoamingAppData, app, sub)));
        t.Add(new CleanTarget(Path.Combine(LocalAppData, "Spotify", "Storage")));
        t.Add(new CleanTarget(Path.Combine(LocalAppData, "Spotify", "Data")));
        t.Add(new CleanTarget(Path.Combine(LocalAppData, "Spotify", "Browser")));
        t.Add(new CleanTarget(Path.Combine(LocalAppData, "Steam", "htmlcache")));
        t.Add(new CleanTarget(Path.Combine(LocalAppData, "Packages", "MicrosoftTeams_8wekyb3d8bbwe", "LocalCache", "Microsoft", "MSTeams", "EBWebView", "Default", "Cache")));
        t.Add(new CleanTarget(Path.Combine(LocalAppData, "Microsoft", "Teams", "Cache")));
        t.Add(new CleanTarget(Path.Combine(LocalAppData, "WhatsApp", "Cache")));
        t.Add(new CleanTarget(Path.Combine(RoamingAppData, "Telegram Desktop", "tdata", "user_data", "cache")));
        t.Add(new CleanTarget(Path.Combine(RoamingAppData, "Telegram Desktop", "tdata", "user_data", "media_cache")));
        t.Add(new CleanTarget(Path.Combine(LocalAppData, "EpicGamesLauncher", "Saved", "webcache")));
        t.Add(new CleanTarget(Path.Combine(LocalAppData, "EpicGamesLauncher", "Saved", "webcache_4430")));
        t.Add(new CleanTarget(Path.Combine(LocalAppData, "Adobe", "Common", "Media Cache Files")));
        t.Add(new CleanTarget(Path.Combine(LocalAppData, "Microsoft", "Office", "16.0", "OfficeFileCache")));
        return t;
    }

    /// <summary>Processos (dos informados) que estão abertos agora.</summary>
    public static List<string> RunningProcesses(IEnumerable<string> names)
    {
        var running = new List<string>();
        foreach (var n in names.Distinct(StringComparer.OrdinalIgnoreCase))
        {
            var ps = Process.GetProcessesByName(n);
            if (ps.Length > 0) running.Add(n);
            foreach (var p in ps) p.Dispose();
        }
        return running;
    }

    /// <summary>Fecha os processos pedindo educadamente e, depois de alguns segundos, à força.</summary>
    public static void CloseProcesses(IEnumerable<string> names)
    {
        var list = names.SelectMany(Process.GetProcessesByName).ToList();
        foreach (var p in list) { try { p.CloseMainWindow(); } catch { } }
        var deadline = DateTime.UtcNow.AddSeconds(6);
        while (DateTime.UtcNow < deadline && list.Any(p => { try { return !p.HasExited; } catch { return false; } })) Thread.Sleep(300);
        foreach (var p in list)
        {
            try { if (!p.HasExited) { p.Kill(true); p.WaitForExit(3000); } } catch { }
            p.Dispose();
        }
    }

    public static string BrowserDisplayName(string process) => process switch
    {
        "chrome" => "Chrome",
        "msedge" => "Edge",
        "brave" => "Brave",
        "opera" => "Opera",
        "vivaldi" => "Vivaldi",
        "firefox" => "Firefox",
        _ => process
    };

    // ------------------------------------------------------------------------------------------------ análise

    public static Task AnalyzeAsync(IReadOnlyList<CleanupCategory> categories, CancellationToken ct) => Task.Run(() =>
    {
        foreach (var c in categories)
        {
            ct.ThrowIfCancellationRequested();
            c.IsScanning = true;
            try
            {
                long bytes = 0;
                var count = 0;
                switch (c.Kind)
                {
                    case CleanupKind.RecycleBin:
                        (bytes, count) = RecycleBinInfo();
                        break;
                    case CleanupKind.ComponentStore:
                        break;
                    case CleanupKind.RestorePoints:
                    {
                        var (n, used) = RestorePointInfo();
                        bytes = used;
                        c.CountLabel = n == 0 ? L.T("nenhum ponto") : n == 1 ? L.T("1 ponto (será mantido)") : n + L.T(" pontos, ") + (n - 1) + L.T(" a apagar");
                        if (n <= 1) bytes = 0;
                        break;
                    }
                    default:
                        foreach (var t in c.Targets)
                            foreach (var f in EnumerateTargetFiles(t))
                            {
                                ct.ThrowIfCancellationRequested();
                                try { bytes += f.Length; count++; } catch { }
                            }
                        break;
                }
                c.SizeBytes = bytes;
                c.FileCount = count;
            }
            catch (OperationCanceledException) { throw; }
            catch (Exception ex) { Log.Warn("Análise de '" + c.Name + "' falhou: " + ex.Message); }
            finally { c.IsScanning = false; }
        }
    }, ct);

    private static IEnumerable<FileInfo> EnumerateTargetFiles(CleanTarget t)
    {
        if (!Directory.Exists(t.Path)) yield break;
        IEnumerable<FileInfo> files;
        try
        {
            files = new DirectoryInfo(t.Path).EnumerateFiles(t.Pattern, new EnumerationOptions
            {
                RecurseSubdirectories = t.Recursive,
                IgnoreInaccessible = true,
                AttributesToSkip = FileAttributes.ReparsePoint,
                MatchType = MatchType.Simple
            });
        }
        catch { yield break; }

        var cutoff = DateTime.UtcNow.AddHours(-t.MinAgeHours);
        foreach (var f in files)
        {
            if (ExclusionService.IsExcluded(f.FullName)) continue;
            if (t.MinAgeHours > 0)
            {
                DateTime w;
                try { w = f.LastWriteTimeUtc; } catch { continue; }
                if (w > cutoff) continue;
            }
            yield return f;
        }
    }

    // ------------------------------------------------------------------------------------------------ limpeza

    public static Task<CleanupResult> CleanAsync(IReadOnlyList<CleanupCategory> categories, IProgress<string>? progress, CancellationToken ct) => Task.Run(() =>
    {
        var total = new CleanupResult();
        foreach (var c in categories)
        {
            ct.ThrowIfCancellationRequested();
            progress?.Report(L.T("Limpando: ") + c.Name);
            try
            {
                var r = c.Kind switch
                {
                    CleanupKind.RecycleBin => EmptyRecycleBin(),
                    CleanupKind.WindowsUpdate => CleanWindowsUpdate(c, progress, ct),
                    CleanupKind.DeliveryOptimization => CleanDeliveryOptimization(c, progress, ct),
                    CleanupKind.ComponentStore => CleanComponentStore(progress, ct),
                    CleanupKind.RestorePoints => DeleteOldRestorePoints(),
                    CleanupKind.ElevatedFolders => CleanElevatedFolders(c, progress, ct),
                    _ => CleanTargets(c, progress, ct)
                };
                total.BytesFreed += r.BytesFreed;
                total.FilesDeleted += r.FilesDeleted;
                total.FilesSkipped += r.FilesSkipped;
                c.Status = r.FilesDeleted == 0 && r.FilesSkipped == 0 && r.BytesFreed == 0
                    ? L.T("Nada a limpar")
                    : Format.Bytes(r.BytesFreed) + L.T(" liberados") + (r.FilesSkipped > 0 ? " • " + r.FilesSkipped + L.T(" em uso (pulados)") : "");
                c.Failed = false;
                c.SizeBytes = Math.Max(0, c.SizeBytes - r.BytesFreed);
                c.FileCount = Math.Max(0, c.FileCount - r.FilesDeleted);
                if (c.Kind == CleanupKind.RestorePoints) c.CountLabel = "";
                c.IsSelected = false;
                Log.Info("Limpeza '" + c.Name + "': " + c.Status);
            }
            catch (OperationCanceledException) { throw; }
            catch (Exception ex)
            {
                c.Status = L.T("Falhou: ") + ex.Message;
                c.Failed = true;
                Log.Error("Limpeza '" + c.Name + "' falhou", ex);
            }
        }
        return total;
    }, ct);

    private static CleanupResult CleanTargets(CleanupCategory c, IProgress<string>? progress, CancellationToken ct)
    {
        var r = new CleanupResult();
        foreach (var t in c.Targets)
        {
            if (!Directory.Exists(t.Path)) continue;
            var n = 0;
            foreach (var f in EnumerateTargetFiles(t).ToList())
            {
                ct.ThrowIfCancellationRequested();
                if ((++n & 255) == 0) progress?.Report(L.T("Limpando: ") + c.Name + " (" + r.FilesDeleted + L.T(" arquivos)"));
                long len = 0;
                try { len = f.Length; } catch { }
                try
                {
                    if ((f.Attributes & FileAttributes.ReadOnly) != 0) f.Attributes = FileAttributes.Normal;
                    f.Delete();
                    r.FilesDeleted++;
                    r.BytesFreed += len;
                }
                catch { r.FilesSkipped++; }
            }
            if (t.Recursive) RemoveEmptyDirectories(t.Path, deleteRoot: t.DeleteRoot);
        }
        return r;
    }

    private static void RemoveEmptyDirectories(string root, bool deleteRoot)
    {
        try
        {
            foreach (var d in Directory.EnumerateDirectories(root))
            {
                if ((new DirectoryInfo(d).Attributes & FileAttributes.ReparsePoint) != 0) continue;
                RemoveEmptyDirectories(d, deleteRoot: true);
            }
            if (deleteRoot && !Directory.EnumerateFileSystemEntries(root).Any())
            {
                try { new DirectoryInfo(root).Attributes = FileAttributes.Directory; } catch { }
                Directory.Delete(root);
            }
        }
        catch { }
    }

    private static long FreeSpace()
    {
        try { return new DriveInfo(SystemDrive).AvailableFreeSpace; } catch { return 0; }
    }

    private static CleanupResult CleanWindowsUpdate(CleanupCategory c, IProgress<string>? progress, CancellationToken ct)
    {
        ProcessUtil.Run("net.exe", "stop wuauserv /y", 60000);
        ProcessUtil.Run("net.exe", "stop bits /y", 60000);
        try { return CleanTargets(c, progress, ct); }
        finally
        {
            ProcessUtil.Run("net.exe", "start bits", 60000);
            ProcessUtil.Run("net.exe", "start wuauserv", 60000);
        }
    }

    private static CleanupResult CleanDeliveryOptimization(CleanupCategory c, IProgress<string>? progress, CancellationToken ct)
    {
        var before = FreeSpace();
        progress?.Report(L.T("Limpando: ") + c.Name + L.T(" (pelo próprio Windows)"));
        var (code, output) = ProcessUtil.Run("powershell.exe",
            "-NoProfile -NonInteractive -ExecutionPolicy Bypass -Command \"Delete-DeliveryOptimizationCache -Force -ErrorAction Stop\"", 300000);
        if (code != 0)
        {
            Log.Warn("Delete-DeliveryOptimizationCache falhou (" + output.Trim() + "); apagando a pasta diretamente.");
            ProcessUtil.Run("net.exe", "stop dosvc /y", 60000);
            try { return CleanTargets(c, progress, ct); }
            finally { ProcessUtil.Run("net.exe", "start dosvc", 60000); }
        }
        return new CleanupResult { BytesFreed = Math.Max(0, FreeSpace() - before), FilesDeleted = c.FileCount };
    }

    private static CleanupResult CleanComponentStore(IProgress<string>? progress, CancellationToken ct)
    {
        var before = FreeSpace();
        progress?.Report(L.T("DISM: limpando o repositório de componentes (pode levar vários minutos)…"));
        var psi = new ProcessStartInfo(ProcessUtil.SystemTool("dism.exe"), "/Online /Cleanup-Image /StartComponentCleanup /NoRestart")
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true
        };
        using var p = Process.Start(psi) ?? throw new InvalidOperationException(L.T("não foi possível iniciar o DISM"));
        p.ErrorDataReceived += (_, _) => { };
        p.OutputDataReceived += (_, e) =>
        {
            // o DISM escreve "[====   45.0%   ]": repassa a porcentagem
            if (e.Data is { } line && line.Contains('%'))
            {
                var m = System.Text.RegularExpressions.Regex.Match(line, @"(\d+[.,]\d)%");
                if (m.Success) progress?.Report(L.T("DISM: limpando o repositório de componentes… ") + m.Groups[1].Value + "%");
            }
        };
        p.BeginOutputReadLine();
        p.BeginErrorReadLine();
        while (!p.WaitForExit(500))
        {
            if (ct.IsCancellationRequested)
            {
                // interromper o DISM no meio pode deixar o repositório inconsistente: espera terminar
                progress?.Report(L.T("DISM: aguardando terminar com segurança (não é possível interromper)…"));
            }
        }
        if (p.ExitCode != 0 && p.ExitCode != 3010) throw new InvalidOperationException(L.T("DISM retornou o código ") + p.ExitCode);
        return new CleanupResult { BytesFreed = Math.Max(0, FreeSpace() - before) };
    }

    private static CleanupResult CleanElevatedFolders(CleanupCategory c, IProgress<string>? progress, CancellationToken ct)
    {
        var before = FreeSpace();
        var r = new CleanupResult();
        foreach (var t in c.Targets)
        {
            if (!Directory.Exists(t.Path)) continue;
            progress?.Report(L.T("Tomando posse de ") + t.Path + "…");
            FsOwnership.TakeRecursive(t.Path, ct);
            progress?.Report(L.T("Apagando ") + t.Path + "…");
            var inner = CleanTargets(new CleanupCategory { Name = c.Name, Targets = [t] }, progress, ct);
            r.FilesDeleted += inner.FilesDeleted;
            r.FilesSkipped += inner.FilesSkipped;
        }
        r.BytesFreed = Math.Max(0, FreeSpace() - before);
        return r;
    }

    // ------------------------------------------------------------------------------------------------ pontos de restauração

    private static (int Count, long UsedBytes) RestorePointInfo()
    {
        var (code, output) = ProcessUtil.Run("powershell.exe",
            "-NoProfile -NonInteractive -ExecutionPolicy Bypass -Command \"$c=@(Get-CimInstance Win32_ShadowCopy -ErrorAction SilentlyContinue).Count; $u=(Get-CimInstance Win32_ShadowStorage -ErrorAction SilentlyContinue | Measure-Object -Property UsedSpace -Sum).Sum; Write-Output ($c.ToString() + ';' + [int64]$u)\"", 60000);
        if (code != 0) return (0, 0);
        var line = output.Split('\n').Select(l => l.Trim()).LastOrDefault(l => l.Contains(';')) ?? "";
        var parts = line.Split(';');
        return parts.Length == 2 && int.TryParse(parts[0], out var n) && long.TryParse(parts[1], out var used) ? (n, used) : (0, 0);
    }

    private static CleanupResult DeleteOldRestorePoints()
    {
        var before = FreeSpace();
        var (code, output) = ProcessUtil.Run("powershell.exe",
            "-NoProfile -NonInteractive -ExecutionPolicy Bypass -Command \"$all=@(Get-CimInstance Win32_ShadowCopy | Sort-Object InstallDate); if ($all.Count -gt 1) { $old=$all | Select-Object -First ($all.Count-1); $old | Remove-CimInstance; Write-Output $old.Count } else { Write-Output 0 }\"", 300000);
        if (code != 0) throw new InvalidOperationException(output.Trim());
        var removed = int.TryParse(output.Split('\n').Select(l => l.Trim()).LastOrDefault(l => l.Length > 0), out var n) ? n : 0;
        return new CleanupResult { FilesDeleted = removed, BytesFreed = Math.Max(0, FreeSpace() - before) };
    }

    // ------------------------------------------------------------------------------------------------ lixeira

    [StructLayout(LayoutKind.Sequential, Pack = 4)]
    private struct SHQUERYRBINFO { public int cbSize; public long i64Size; public long i64NumItems; }

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    private static extern int SHQueryRecycleBinW(string? pszRootPath, ref SHQUERYRBINFO pSHQueryRBInfo);

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    private static extern int SHEmptyRecycleBinW(IntPtr hwnd, string? pszRootPath, uint dwFlags);

    private const uint SHERB_NOCONFIRMATION = 0x1, SHERB_NOPROGRESSUI = 0x2, SHERB_NOSOUND = 0x4;

    public static (long Bytes, int Items) RecycleBinInfo()
    {
        try
        {
            var info = new SHQUERYRBINFO { cbSize = Marshal.SizeOf<SHQUERYRBINFO>() };
            var hr = SHQueryRecycleBinW(null, ref info);
            return hr == 0 ? (info.i64Size, (int)Math.Min(int.MaxValue, info.i64NumItems)) : (0, 0);
        }
        catch { return (0, 0); }
    }

    private static CleanupResult EmptyRecycleBin()
    {
        var (bytes, items) = RecycleBinInfo();
        if (items == 0) return new CleanupResult();
        var hr = SHEmptyRecycleBinW(IntPtr.Zero, null, SHERB_NOCONFIRMATION | SHERB_NOPROGRESSUI | SHERB_NOSOUND);
        if (hr != 0 && hr != unchecked((int)0x8000FFFF)) throw new InvalidOperationException("SHEmptyRecycleBin retornou 0x" + hr.ToString("X8"));
        return new CleanupResult { BytesFreed = bytes, FilesDeleted = items };
    }
}

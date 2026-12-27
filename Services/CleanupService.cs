using System.Diagnostics;
using System.Runtime.InteropServices;
using LiberaEspaco.Infrastructure;
using LiberaEspaco.Models;
using LiberaEspaco.Native;

namespace LiberaEspaco.Services;

/// <summary>
/// Um alvo de limpeza: pasta cujo conteúdo é apagado (ou arquivos por padrão). Os arquivos cobertos por <paramref name="Except"/>
/// ficam de fora: pertencem a outra categoria e não podem ser contados duas vezes. <paramref name="KeepActiveHours"/>: cada subpasta em que
/// algo mudou nesse prazo, ou de onde um programa está rodando, fica inteira.
/// </summary>
public sealed record CleanTarget(string Path, string Pattern = "*", bool Recursive = true, double MinAgeHours = 0, bool DeleteRoot = false, CleanTarget? Except = null, double KeepActiveHours = 0);

public enum CleanupKind { Files, RecycleBin, WindowsUpdate, DeliveryOptimization, ComponentStore, RestorePoints, ElevatedFolders }

public sealed class CleanupCategory : ObservableObject, ICheckable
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
    public long SizeBytes { get => _sizeBytes; set { if (Set(ref _sizeBytes, value)) SizeChanged(); } }

    private int _fileCount;
    public int FileCount { get => _fileCount; set { if (Set(ref _fileCount, value)) SizeChanged(); } }

    private bool _isScanning;
    public bool IsScanning { get => _isScanning; set { if (Set(ref _isScanning, value)) SizeChanged(); } }

    private bool _analyzed;
    /// <summary>Já foi medida: antes disso, 0 não quer dizer "vazio".</summary>
    public bool Analyzed { get => _analyzed; set { if (Set(ref _analyzed, value)) SizeChanged(); } }

    private string _countLabel = "";
    /// <summary>Texto alternativo da contagem (ex.: "2 de 3 pontos serão apagados").</summary>
    public string CountLabel { get => _countLabel; set { if (Set(ref _countLabel, value)) SizeChanged(); } }

    private void SizeChanged()
    {
        OnPropertyChanged(nameof(SizeLabel));
        OnPropertyChanged(nameof(CountText));
        OnPropertyChanged(nameof(SizeText));
    }

    private string _status = "";
    public string Status { get => _status; set => Set(ref _status, value); }

    private bool _failed;
    public bool Failed { get => _failed; set => Set(ref _failed, value); }

    public bool IsAvailable => !RequiresAdmin || ViewModels.MainViewModel.IsElevated;
    public bool CanCheck => IsAvailable;

    /// <summary>Tamanho, ou o motivo de ainda não haver um.</summary>
    public string SizeLabel
    {
        get
        {
            if (IsScanning) return L.T("analisando…");
            if (SizeUnknown) return IsAvailable ? L.T("calculado ao limpar") : "";
            if (SizeBytes > 0) return Format.Bytes(SizeBytes);
            if (!IsAvailable && FileCount == 0) return ""; // sem administrador a pasta não pode ser lida: CountText explica
            if (!Analyzed) return L.T("não informado");
            if (CountLabel.Length > 0) return "";
            return FileCount == 0 ? L.T("vazio") : Format.Bytes(0);
        }
    }

    public string CountText => IsScanning ? "" : !IsAvailable ? L.T("requer administrador") : CountLabel.Length > 0 ? CountLabel : FileCount > 0 ? L.P(FileCount, "{0:N0} arquivo", "{0:N0} arquivos") : "";

    public string SizeText => SizeLabel.Length > 0 && CountText.Length > 0 ? SizeLabel + " • " + CountText : SizeLabel + CountText;
}

/// <summary>Resultado de uma categoria.</summary>
public sealed record CleanupItemResult(string Name, string Glyph, long Bytes, string Status, bool Failed);

public sealed class CleanupResult
{
    public long BytesFreed { get; set; }
    public int FilesDeleted { get; set; }
    public int FilesSkipped { get; set; }
    /// <summary>Interrompida pelo usuário: os números são do que chegou a ser apagado.</summary>
    public bool Canceled { get; set; }
    /// <summary>O que cada categoria rendeu, na ordem da limpeza.</summary>
    public List<CleanupItemResult> Items { get; } = [];

    internal void Add(CleanupResult r)
    {
        BytesFreed += r.BytesFreed;
        FilesDeleted += r.FilesDeleted;
        FilesSkipped += r.FilesSkipped;
    }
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
        var temp = Path.GetTempPath().TrimEnd('\\');
        var oldLogs = new CleanTarget(temp, "*.log", Recursive: false, MinAgeHours: 24 * 7);
        var list = new List<CleanupCategory>
        {
            // ---------------------------------------------------------------- temporários
            new()
            {
                Id = "user-temp", Group = GroupTemp, Name = "Arquivos temporários do usuário", Glyph = "\uE8B7",
                Description = "%TEMP%: sobras de instaladores, extrações e programas. Pastas usadas nas últimas 24 horas ficam inteiras.",
                Targets = [new CleanTarget(temp, MinAgeHours: 1, Except: oldLogs, KeepActiveHours: 24)]
            },
            new()
            {
                Id = "win-temp", Group = GroupTemp, Name = "Arquivos temporários do Windows", Glyph = "\uE770", RequiresAdmin = true,
                Description = @"C:\Windows\Temp: temporários do sistema e de serviços.",
                Targets = [new CleanTarget(Path.Combine(WindowsDir, "Temp"), MinAgeHours: 1, KeepActiveHours: 24)]
            },
            new()
            {
                Id = "logs", Group = GroupTemp, Name = "Logs antigos de instaladores", Glyph = "\uE9D9",
                Description = "Arquivos .log soltos em %TEMP%, inclusive os do Windows Installer, com mais de 7 dias.",
                Targets = [oldLogs]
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
                Description = "INetCache, usado por componentes do sistema (Explorer, apps antigos).",
                Targets = [new CleanTarget(Path.Combine(LocalAppData, "Microsoft", "Windows", "INetCache"))]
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
                Description = "Discord, Steam (páginas web), Teams, Slack, VS Code, WhatsApp, Telegram, Epic Games. Os apps recriam o cache ao abrir. Logins e configurações ficam.",
                Targets = AppCacheTargets()
            },
            new()
            {
                Id = "app-logs", Group = GroupApps, Name = "Logs de aplicativos", Glyph = "\uE9D9",
                Description = "Registros do Discord, Steam, Teams, Slack, VS Code e Epic Games com mais de 7 dias. Só servem para diagnosticar problemas.",
                Targets = AppLogTargets()
            },
            new()
            {
                Id = "spotify", Group = GroupApps, Name = "Músicas em cache do Spotify", Glyph = "\uE8D6", DefaultSelected = false,
                Description = "Trechos já ouvidos e músicas baixadas para ouvir sem internet. O login fica.",
                Warning = "As músicas baixadas no Spotify precisarão ser baixadas de novo.",
                Targets =
                [
                    new CleanTarget(Path.Combine(LocalAppData, "Spotify", "Storage")),
                    new CleanTarget(Path.Combine(LocalAppData, "Spotify", "Data")),
                    .. ChromiumCache(Path.Combine(LocalAppData, "Spotify", "Browser")),
                ]
            },
            new()
            {
                Id = "adobe-media", Group = GroupApps, Name = "Cache de mídia da Adobe", Glyph = "\uE714", DefaultSelected = false,
                Description = "Prévias de áudio e vídeo do Premiere e do After Effects. Os programas geram tudo de novo ao abrir cada projeto.",
                Targets =
                [
                    new CleanTarget(Path.Combine(RoamingAppData, "Adobe", "Common", "Media Cache Files")),
                    new CleanTarget(Path.Combine(LocalAppData, "Adobe", "Common", "Media Cache Files")),
                ]
            },
            new()
            {
                Id = "nvidia-installers", Group = GroupApps, Name = "Instaladores de driver da NVIDIA", Glyph = "\uE950", DefaultSelected = false, RequiresAdmin = true,
                Description = "Pacotes de driver já baixados e extraídos pelo NVIDIA App e pelo instalador. O driver instalado continua funcionando.",
                Warning = "Para reinstalar o driver da NVIDIA será preciso baixá-lo de novo.",
                Targets =
                [
                    // só os pacotes: Installer2 (Program Files) é usado para desinstalar o driver e não entra
                    new CleanTarget(Path.Combine(SystemDrive, "NVIDIA", "DisplayDriver"), MinAgeHours: 24),
                    new CleanTarget(Path.Combine(ProgramData, "NVIDIA Corporation", "NVIDIA App", "UpdateFramework", "ota-artifacts", "grd"), MinAgeHours: 24),
                    new CleanTarget(Path.Combine(ProgramData, "NVIDIA Corporation", "NVIDIA App", "UpdateFramework", "ota-artifacts", "crd"), MinAgeHours: 24),
                    new CleanTarget(Path.Combine(ProgramData, "NVIDIA Corporation", "Downloader"), "*.exe", MinAgeHours: 24),
                ]
            },
            new()
            {
                Id = "shaders", Group = GroupApps, Name = "Cache de shaders (GPU)", Glyph = "\uE7F4", DefaultSelected = false,
                Description = "DirectX, NVIDIA, AMD, Intel e Steam. Libera bastante espaço, mas os jogos recompilam os shaders (engasgos nas primeiras partidas).",
                Warning = "O cache de shaders será apagado: jogos podem engasgar nas primeiras partidas.",
                Targets =
                [
                    new CleanTarget(Path.Combine(LocalAppData, "D3DSCache")),
                    new CleanTarget(Path.Combine(LocalAppData, "NVIDIA", "DXCache")),
                    new CleanTarget(Path.Combine(LocalAppData, "NVIDIA", "GLCache")),
                    new CleanTarget(Path.Combine(LocalLow, "NVIDIA", "DXCache")),
                    new CleanTarget(Path.Combine(LocalLow, "NVIDIA", "PerDriverVersion", "DXCache")),
                    new CleanTarget(Path.Combine(ProgramData, "NVIDIA Corporation", "NV_Cache")),
                    new CleanTarget(Path.Combine(LocalAppData, "AMD", "DxCache")),
                    new CleanTarget(Path.Combine(LocalAppData, "AMD", "DxcCache")),
                    new CleanTarget(Path.Combine(LocalAppData, "AMD", "GLCache")),
                    new CleanTarget(Path.Combine(LocalAppData, "AMD", "VkCache")),
                    new CleanTarget(Path.Combine(LocalLow, "AMD", "DxCache")),
                    new CleanTarget(Path.Combine(LocalLow, "Intel", "ShaderCache")),
                    .. OrphanService.SteamLibraries().Select(lib => new CleanTarget(Path.Combine(lib, "steamapps", "shadercache"))),
                ]
            },
            new()
            {
                Id = "devtools", Group = GroupApps, Name = "Cache de ferramentas de desenvolvimento", Glyph = "\uE943", DefaultSelected = false,
                Description = "npm, pip, uv, NuGet (http-cache), Yarn, Composer, Gradle, Go e Cargo. Os pacotes são baixados de novo quando necessário.",
                Targets =
                [
                    new CleanTarget(Path.Combine(LocalAppData, "npm-cache")),
                    new CleanTarget(Path.Combine(LocalAppData, "pip", "cache")),
                    new CleanTarget(Path.Combine(LocalAppData, "NuGet", "v3-cache")),
                    new CleanTarget(Path.Combine(LocalAppData, "NuGet", "http-cache")),
                    new CleanTarget(Path.Combine(LocalAppData, "Yarn", "Cache")),
                    new CleanTarget(Path.Combine(LocalAppData, "Composer", "files")),
                    new CleanTarget(Path.Combine(UserProfile, ".gradle", "caches")),
                    new CleanTarget(Path.Combine(LocalAppData, "uv", "cache")),
                    new CleanTarget(Path.Combine(LocalAppData, "go-build")),
                    new CleanTarget(Path.Combine(UserProfile, ".cargo", "registry", "cache")),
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
                Description = "Apaga os pontos de restauração, menos o mais recente de cada unidade.",
                Warning = "Os pontos de restauração antigos serão apagados (o mais recente de cada unidade é mantido).",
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
            // o Opera guarda o perfil em Roaming e o cache em Local
            var dirs = new List<string> { p.Dir };
            if (p.Dir.StartsWith(RoamingAppData + "\\", StringComparison.OrdinalIgnoreCase)) dirs.Add(LocalAppData + p.Dir[RoamingAppData.Length..]);
            foreach (var dir in dirs)
            foreach (var sub in new[] { "Cache", "Code Cache", "GPUCache", "Service Worker\\CacheStorage", "Service Worker\\ScriptCache", "DawnCache", "DawnGraphiteCache", "DawnWebGPUCache", "GrShaderCache", "ShaderCache", "Media Cache" })
                targets.Add(new CleanTarget(Path.Combine(dir, sub)));
        }
        foreach (var root in profiles.Where(p => !p.IsFirefox).Select(p => p.Root).Distinct(StringComparer.OrdinalIgnoreCase))
            foreach (var sub in new[] { "ShaderCache", "GrShaderCache", "GraphiteDawnCache" })
                targets.Add(new CleanTarget(Path.Combine(root, sub)));
        return targets.Distinct().ToList(); // no Opera a raiz é o próprio perfil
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

    /// <summary>Só as subpastas de cache de um perfil Chromium/Electron. Cookies, logins e Local Storage ficam ao lado e não entram.</summary>
    private static IEnumerable<CleanTarget> ChromiumCache(string profile) =>
        new[] { "Cache", "Code Cache", "GPUCache", "DawnCache", "DawnGraphiteCache", "DawnWebGPUCache", "GrShaderCache", "ShaderCache" }
            .Select(sub => new CleanTarget(Path.Combine(profile, sub)));

    private static IEnumerable<string> SubFolders(string dir, string pattern = "*")
    {
        try { return Directory.Exists(dir) ? Directory.GetDirectories(dir, pattern) : []; } catch { return []; }
    }

    private static readonly string[] TeamsPackages = ["MSTeams_8wekyb3d8bbwe", "MicrosoftTeams_8wekyb3d8bbwe"];
    private static string TeamsData(string package) => Path.Combine(LocalAppData, "Packages", package, "LocalCache", "Microsoft", "MSTeams");

    private static List<CleanTarget> AppCacheTargets()
    {
        var t = new List<CleanTarget>();
        foreach (var app in new[] { "discord", "discordcanary", "discordptb", "Code", "Slack", "Teams", "Notion", "Figma", "Postman", "obsidian" })
            t.AddRange(ChromiumCache(Path.Combine(RoamingAppData, app)));
        t.Add(new CleanTarget(Path.Combine(RoamingAppData, "Code", "CachedData")));
        t.Add(new CleanTarget(Path.Combine(RoamingAppData, "Code", "CachedExtensionVSIXs")));
        // o htmlcache da Steam e o webcache da Epic são perfis de navegador completos: apagar tudo tiraria o login das páginas
        var steamWeb = Path.Combine(LocalAppData, "Steam", "htmlcache");
        t.AddRange(ChromiumCache(steamWeb));
        t.AddRange(ChromiumCache(Path.Combine(steamWeb, "Default")));
        foreach (var web in SubFolders(Path.Combine(LocalAppData, "EpicGamesLauncher", "Saved"), "webcache*"))
        {
            t.AddRange(ChromiumCache(web));
            t.AddRange(ChromiumCache(Path.Combine(web, "Default")));
        }
        foreach (var package in TeamsPackages)
            foreach (var profile in SubFolders(Path.Combine(TeamsData(package), "EBWebView")))
                t.AddRange(ChromiumCache(profile));
        t.Add(new CleanTarget(Path.Combine(LocalAppData, "Microsoft", "Teams", "Cache")));
        t.Add(new CleanTarget(Path.Combine(LocalAppData, "WhatsApp", "Cache")));
        t.Add(new CleanTarget(Path.Combine(RoamingAppData, "Telegram Desktop", "tdata", "user_data", "cache")));
        t.Add(new CleanTarget(Path.Combine(RoamingAppData, "Telegram Desktop", "tdata", "user_data", "media_cache")));
        // o OfficeFileCache fica de fora de propósito: guarda alterações ainda não enviadas ao OneDrive/SharePoint
        return t;
    }

    private static List<CleanTarget> AppLogTargets()
    {
        const double week = 24 * 7;
        var t = new List<CleanTarget>();
        foreach (var app in new[] { "discord", "discordcanary", "discordptb", "Code", "Slack" })
            t.Add(new CleanTarget(Path.Combine(RoamingAppData, app, "logs"), MinAgeHours: week));
        foreach (var package in TeamsPackages) t.Add(new CleanTarget(Path.Combine(TeamsData(package), "Logs"), MinAgeHours: week));
        t.Add(new CleanTarget(Path.Combine(LocalAppData, "EpicGamesLauncher", "Saved", "Logs"), MinAgeHours: week));
        if (OrphanService.SteamFolder() is { Length: > 0 } steam)
        {
            t.Add(new CleanTarget(Path.Combine(steam, "logs"), MinAgeHours: week));
            t.Add(new CleanTarget(Path.Combine(steam, "dumps"), MinAgeHours: week));
        }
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
                        // o Windows só informa o espaço total dos pontos, não o de cada um: nada de estimar quanto será liberado
                        if (c.IsAvailable) c.CountLabel = RestorePointLabel(RestorePointInfo());
                        break;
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
                c.Analyzed = true;
            }
            catch (OperationCanceledException) { throw; }
            catch (Exception ex)
            {
                c.Analyzed = false;
                Log.Warn("Análise de '" + c.Name + "' falhou: " + ex.Message);
            }
            finally { c.IsScanning = false; }
        }
    }, ct);

    internal static IEnumerable<FileInfo> EnumerateTargetFiles(CleanTarget t)
    {
        if (!Directory.Exists(t.Path) || (t.DeleteRoot && IsLink(t.Path))) yield break;
        IEnumerable<FileInfo> files;
        try
        {
            files = new DirectoryInfo(t.Path).EnumerateFiles(t.Pattern, new EnumerationOptions
            {
                RecurseSubdirectories = t.Recursive,
                IgnoreInaccessible = true,
                AttributesToSkip = FileAttributes.ReparsePoint, // não entra em junções nem segue links
                MatchType = MatchType.Simple
            });
        }
        catch { yield break; }

        var now = DateTime.UtcNow;
        var active = ActiveFolders(t, now);
        foreach (var f in files)
        {
            if (active.Count > 0 && TopFolder(t.Path, f.FullName) is { } top && active.Contains(top)) continue;
            if (ExclusionService.IsExcluded(f.FullName) || !IsOldEnough(f, t.MinAgeHours, now)) continue;
            if (t.Except is { } other && Covers(other, f, now)) continue;
            yield return f;
        }
    }

    /// <summary>
    /// Subpastas do alvo que ficam inteiras. Olhar arquivo por arquivo não basta: um programa extraído ontem e em uso hoje
    /// perderia as peças que não estão abertas neste instante.
    /// </summary>
    internal static HashSet<string> ActiveFolders(CleanTarget t, DateTime nowUtc)
    {
        var active = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        if (t.KeepActiveHours <= 0) return active;
        foreach (var exe in SystemUsage.RunningPaths())
            if (TopFolder(t.Path, exe) is { } running) active.Add(running);
        try
        {
            var all = new EnumerationOptions { RecurseSubdirectories = true, IgnoreInaccessible = true, AttributesToSkip = FileAttributes.ReparsePoint };
            foreach (var dir in new DirectoryInfo(t.Path).EnumerateDirectories("*", new EnumerationOptions { IgnoreInaccessible = true, AttributesToSkip = FileAttributes.ReparsePoint }))
            {
                if (active.Contains(dir.Name)) continue;
                try { if (dir.EnumerateFiles("*", all).Any(f => !IsOldEnough(f, t.KeepActiveHours, nowUtc))) active.Add(dir.Name); }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { active.Add(dir.Name); } // na dúvida, fica
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        return active;
    }

    /// <summary>Nome da subpasta direta de <paramref name="root"/> que contém o arquivo, ou null se ele está solto na raiz ou fora dela.</summary>
    private static string? TopFolder(string root, string file)
    {
        var prefix = root.TrimEnd('\\') + "\\";
        if (!file.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)) return null;
        var end = file.IndexOf('\\', prefix.Length);
        return end < 0 ? null : file[prefix.Length..end];
    }

    /// <summary>
    /// Vale a data mais nova entre criação e alteração: um arquivo recém-extraído de um .zip mantém a data antiga de alteração,
    /// e o instalador que acabou de criá-lo ainda precisa dele.
    /// </summary>
    private static bool IsOldEnough(FileSystemInfo f, double hours, DateTime nowUtc)
    {
        if (hours <= 0) return true;
        try
        {
            var limit = nowUtc.AddHours(-hours);
            return f.LastWriteTimeUtc <= limit && f.CreationTimeUtc <= limit;
        }
        catch { return false; }
    }

    private static bool Covers(CleanTarget t, FileInfo f, DateTime nowUtc)
    {
        var dir = f.DirectoryName ?? "";
        var inside = dir.Equals(t.Path, StringComparison.OrdinalIgnoreCase) || (t.Recursive && dir.StartsWith(t.Path + "\\", StringComparison.OrdinalIgnoreCase));
        return inside && System.IO.Enumeration.FileSystemName.MatchesSimpleExpression(t.Pattern, f.Name) && IsOldEnough(f, t.MinAgeHours, nowUtc);
    }

    private static bool IsLink(string path)
    {
        try { return (File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0; } catch { return false; }
    }

    // ------------------------------------------------------------------------------------------------ limpeza

    public static Task<CleanupResult> CleanAsync(IReadOnlyList<CleanupCategory> categories, IProgress<string>? progress, CancellationToken ct) => Task.Run(() =>
    {
        var total = new CleanupResult();
        foreach (var c in categories)
        {
            if (ct.IsCancellationRequested) { total.Canceled = true; break; }
            progress?.Report(L.T("Limpando: ") + c.Name);
            // r é preenchido aos poucos: se o usuário cancelar no meio, o que já foi apagado continua contado
            var r = new CleanupResult();
            try
            {
                switch (c.Kind)
                {
                    case CleanupKind.RecycleBin: EmptyRecycleBin(r); break;
                    case CleanupKind.WindowsUpdate: CleanWindowsUpdate(c, r, progress, ct); break;
                    case CleanupKind.DeliveryOptimization: CleanDeliveryOptimization(c, r, progress, ct); break;
                    case CleanupKind.ComponentStore: CleanComponentStore(r, progress, ct); break;
                    case CleanupKind.RestorePoints: DeleteOldRestorePoints(r); break;
                    case CleanupKind.ElevatedFolders: CleanElevatedFolders(c, r, progress, ct); break;
                    default: CleanTargets(c, r, progress, ct); break;
                }
                c.Status = r.FilesDeleted == 0 && r.FilesSkipped == 0 && r.BytesFreed == 0
                    ? L.T("Nada a limpar")
                    : Format.Bytes(r.BytesFreed) + L.T(" liberados") + (r.FilesSkipped > 0 ? " • " + SkippedText(r.FilesSkipped) : "");
                c.Failed = false;
                if (c.Kind == CleanupKind.RestorePoints) c.CountLabel = "";
                c.IsSelected = false;
                Log.Info("Limpeza '" + c.Name + "': " + c.Status);
            }
            catch (OperationCanceledException)
            {
                total.Canceled = true;
                c.Status = L.T("Cancelada: ") + Format.Bytes(r.BytesFreed) + L.T(" liberados");
                Log.Info("Limpeza '" + c.Name + "' cancelada pelo usuário: " + Format.Bytes(r.BytesFreed) + " liberados.");
            }
            catch (Exception ex)
            {
                c.Status = L.T("Falhou: ") + ex.Message;
                c.Failed = true;
                Log.Error("Limpeza '" + c.Name + "' falhou", ex);
            }
            total.Add(r);
            total.Items.Add(new(c.Name, c.Glyph, r.BytesFreed, c.Status, c.Failed));
            c.SizeBytes = Math.Max(0, c.SizeBytes - r.BytesFreed);
            c.FileCount = Math.Max(0, c.FileCount - r.FilesDeleted);
            if (total.Canceled) break;
        }
        return total;
    });

    public static string SkippedText(int n) => L.P(n, "{0:N0} pulado (em uso ou sem permissão)", "{0:N0} pulados (em uso ou sem permissão)");

    private static void CleanTargets(CleanupCategory c, CleanupResult r, IProgress<string>? progress, CancellationToken ct)
    {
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
            if (t.Recursive) RemoveEmptyDirectories(t.Path, t, isRoot: true, ActiveFolders(t, DateTime.UtcNow));
        }
    }

    /// <summary>Apaga as pastas que ficaram vazias. Junções nunca são seguidas: só em pastas apagadas por inteiro o link (não o destino) é removido.</summary>
    private static void RemoveEmptyDirectories(string dir, CleanTarget t, bool isRoot, HashSet<string>? keep = null)
    {
        try
        {
            if (ExclusionService.IsExcluded(dir)) return;
            if (IsLink(dir))
            {
                if (t.DeleteRoot) Directory.Delete(dir, false);
                return;
            }
            foreach (var d in Directory.GetDirectories(dir))
                if (keep?.Contains(Path.GetFileName(d)) != true) RemoveEmptyDirectories(d, t, isRoot: false);
            if (t.DeleteRoot)
                foreach (var f in Directory.GetFiles(dir)) if (IsLink(f) && !ExclusionService.IsExcluded(f)) File.Delete(f);
            if (isRoot && !t.DeleteRoot) return;
            var info = new DirectoryInfo(dir);
            // pasta recém-criada: algum programa pode estar prestes a usá-la (a data de alteração muda quando apagamos o que há dentro)
            if (t.MinAgeHours > 0 && info.CreationTimeUtc > DateTime.UtcNow.AddHours(-t.MinAgeHours)) return;
            if (info.EnumerateFileSystemInfos().Any()) return;
            try { info.Attributes = FileAttributes.Directory; } catch { }
            Directory.Delete(dir);
        }
        catch { }
    }

    private static long FreeSpace()
    {
        try { return new DriveInfo(SystemDrive).AvailableFreeSpace; } catch { return 0; }
    }

    // caminho completo: um executável com o mesmo nome ao lado do app não pode ser chamado como administrador
    private static readonly string Net = Path.Combine(Environment.SystemDirectory, "net.exe");
    private static readonly string PowerShell = Path.Combine(Environment.SystemDirectory, "WindowsPowerShell", "v1.0", "powershell.exe");
    private const string PsArgs = "-NoProfile -NonInteractive -ExecutionPolicy Bypass -Command ";

    /// <summary>Para o serviço e diz se é preciso iniciá-lo depois (o net.exe devolve 2 quando ele já estava parado).</summary>
    private static bool StopService(string name) => ProcessUtil.Run(Net, "stop " + name + " /y", 60000).ExitCode != 2;

    private static void CleanWindowsUpdate(CleanupCategory c, CleanupResult r, IProgress<string>? progress, CancellationToken ct)
    {
        var wu = StopService("wuauserv");
        var bits = StopService("bits");
        try { CleanTargets(c, r, progress, ct); }
        finally
        {
            if (bits) ProcessUtil.Run(Net, "start bits", 60000);
            if (wu) ProcessUtil.Run(Net, "start wuauserv", 60000);
        }
    }

    private static void CleanDeliveryOptimization(CleanupCategory c, CleanupResult r, IProgress<string>? progress, CancellationToken ct)
    {
        var before = FreeSpace();
        progress?.Report(L.T("Limpando: ") + c.Name + L.T(" (pelo próprio Windows)"));
        var (code, output) = ProcessUtil.Run(PowerShell, PsArgs + "\"Delete-DeliveryOptimizationCache -Force -ErrorAction Stop\"", 300000);
        if (code == 0)
        {
            r.BytesFreed = Math.Max(0, FreeSpace() - before);
            r.FilesDeleted = c.FileCount;
            return;
        }
        Log.Warn("Delete-DeliveryOptimizationCache falhou (" + output.Trim() + "); apagando a pasta diretamente.");
        var restart = StopService("dosvc");
        try { CleanTargets(c, r, progress, ct); }
        finally { if (restart) ProcessUtil.Run(Net, "start dosvc", 60000); }
    }

    private static void CleanComponentStore(CleanupResult r, IProgress<string>? progress, CancellationToken ct)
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
        r.BytesFreed = Math.Max(0, FreeSpace() - before);
    }

    private static void CleanElevatedFolders(CleanupCategory c, CleanupResult r, IProgress<string>? progress, CancellationToken ct)
    {
        foreach (var t in c.Targets)
        {
            if (!Directory.Exists(t.Path)) continue;
            progress?.Report(L.T("Tomando posse de ") + t.Path + "…");
            if (!IsLink(t.Path)) FsOwnership.TakeRecursive(t.Path, ct);
            progress?.Report(L.T("Apagando ") + t.Path + "…");
            CleanTargets(new CleanupCategory { Name = c.Name, Targets = [t] }, r, progress, ct);
        }
    }

    // ------------------------------------------------------------------------------------------------ pontos de restauração

    // Só cópias de sombra de pontos de restauração (as de programas de backup não são "client accessible").
    // Cada ponto tem uma cópia por unidade protegida: a mais recente de CADA unidade fica.
    private const string RestoreList =
        "$all=@(Get-CimInstance Win32_ShadowCopy -ErrorAction Stop | Where-Object { $_.ClientAccessible -and $_.Persistent }); " +
        "$old=@($all | Group-Object VolumeName | ForEach-Object { $_.Group | Sort-Object InstallDate | Select-Object -SkipLast 1 }); ";

    /// <summary>(total, a apagar), ou null se o Windows não respondeu.</summary>
    private static (int Total, int Old)? RestorePointInfo()
    {
        var (code, output) = ProcessUtil.Run(PowerShell, PsArgs + "\"" + RestoreList + "Write-Output ($all.Count.ToString() + ';' + $old.Count)\"", 60000);
        return code == 0 ? ParseRestorePoints(output) : null;
    }

    internal static (int Total, int Old)? ParseRestorePoints(string output)
    {
        var parts = (output.Split('\n').Select(l => l.Trim()).LastOrDefault(l => l.Contains(';')) ?? "").Split(';');
        return parts.Length == 2 && int.TryParse(parts[0], out var total) && int.TryParse(parts[1], out var old) ? (total, old) : null;
    }

    internal static string RestorePointLabel((int Total, int Old)? info) => info switch
    {
        null => L.T("não informado"),
        { Total: 0 } => L.T("nenhum ponto"),
        { Old: 0 } => L.T("nada a apagar"),
        var (total, old) => L.F("{0} de {1} serão apagados", old, total)
    };

    private static void DeleteOldRestorePoints(CleanupResult r)
    {
        var before = FreeSpace();
        var (code, output) = ProcessUtil.Run(PowerShell, PsArgs + "\"" + RestoreList + "$old | Remove-CimInstance -ErrorAction Stop; Write-Output $old.Count\"", 300000);
        if (code != 0) throw new InvalidOperationException(output.Trim());
        r.FilesDeleted = int.TryParse(output.Split('\n').Select(l => l.Trim()).LastOrDefault(l => l.Length > 0), out var n) ? n : 0;
        r.BytesFreed = Math.Max(0, FreeSpace() - before);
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

    private static void EmptyRecycleBin(CleanupResult r)
    {
        var (bytes, items) = RecycleBinInfo();
        if (items == 0) return;
        var hr = SHEmptyRecycleBinW(IntPtr.Zero, null, SHERB_NOCONFIRMATION | SHERB_NOPROGRESSUI | SHERB_NOSOUND);
        if (hr != 0 && hr != unchecked((int)0x8000FFFF)) throw new InvalidOperationException("SHEmptyRecycleBin retornou 0x" + hr.ToString("X8"));
        r.BytesFreed = bytes;
        r.FilesDeleted = items;
    }
}

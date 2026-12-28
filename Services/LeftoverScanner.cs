using System.Text;
using System.Text.RegularExpressions;
using LiberaEspaco.Models;
using Microsoft.Win32;

namespace LiberaEspaco.Services;

/// <summary>
/// Varredura profunda de resquícios de um programa: pastas, arquivos, atalhos, chaves e valores de registro,
/// serviços, tarefas agendadas e segmentos da variável PATH. Trabalha com heurísticas de nome e caminho,
/// classificando cada achado por nível de confiança.
/// </summary>
public sealed class LeftoverScanner
{
    private readonly InstalledApp _app;
    private readonly IProgress<string>? _progress;
    private readonly CancellationToken _ct;
    private readonly Dictionary<string, LeftoverItem> _items = new(StringComparer.OrdinalIgnoreCase);

    private readonly HashSet<string> _strong = new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<string> _medium = new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<string> _weak = new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<string> _exeNames = new(StringComparer.OrdinalIgnoreCase);
    private readonly List<string> _pathHints = [];
    private readonly List<string> _guids = [];

    private static readonly string SystemDrive = Path.GetPathRoot(Environment.GetFolderPath(Environment.SpecialFolder.Windows)) ?? @"C:\";
    private static readonly string WindowsDir = Environment.GetFolderPath(Environment.SpecialFolder.Windows);
    private static readonly string ProgramFiles = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles);
    private static readonly string ProgramFilesX86 = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86);
    private static readonly string ProgramData = Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData);
    private static readonly string LocalAppData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
    private static readonly string RoamingAppData = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
    private static readonly string UserProfile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
    private static readonly string LocalLow = Path.Combine(UserProfile, "AppData", "LocalLow");
    private static readonly string Temp = Path.GetTempPath().TrimEnd('\\');

    private static readonly HashSet<string> StopWords = new(StringComparer.OrdinalIgnoreCase)
    {
        "the","and","for","com","app","apps","application","applications","program","programs","software","tool","tools",
        "utility","utilities","suite","version","versao","edition","update","updates","updater","installer","setup",
        "client","launcher","manager","player","studio","service","services","center","control","driver","drivers",
        "assistant","security","runtime","redistributable","package","packages","x64","x86","win64","win32","bit","bits",
        "windows","microsoft","inc","ltd","llc","corp","corporation","gmbh","ltda","co","technologies","technology","systems",
        "labs","lab","limited","company","international","group","team","official","free","pro","plus","home","basic",
        "premium","ultimate","professional","enterprise","trial","beta","alpha","preview","release","current","bin","lib",
        "data","cache","temp","common","shared","files","file","user","users","local","roaming","default","new","old","my",
        "de","do","da","para","amd64","arm64","x64bit","x86bit","64bit","32bit","desktop","web","online","online","install",
        "helper","module","modules","core","engine","extension","extensions","plugin","plugins","viewer","editor","reader",
        "console","portable","standalone","full","lite","mini","dev","sdk","kit","framework","library","libraries","net","nt",
        "test","tests","testing","demo","sample","samples","example","examples","temp","tmp","backup","backups","config","settings",
        "system","server","host","agent","monitor","display","audio","video","network","device","devices","support","compat"
    };

    private static readonly HashSet<string> ProtectedNames = new(StringComparer.OrdinalIgnoreCase)
    {
        "microsoft","windows","windows nt","classes","policies","wow6432node","clients","registeredapplications","common files",
        "windowsapps","windowspowershell","system32","syswow64","programdata","users","public","default","temp","packages",
        "programs","startup","start menu","desktop","documents","odbc","internet explorer","windows defender","windows mail",
        "windows media player","windows photo viewer","windows security","windows sidebar","msbuild","dotnet",
        "reference assemblies","microsoft shared","installshield installation information","uninstall information",
        "modifiablewindowsapps","windows kits","microsoft sdks","windows multimedia platform","windows portable devices",
        "local settings","appdata","application data","local","locallow","roaming","program files","program files (x86)",
        "windows defender advanced threat protection","windows photo viewer","windowsapps","system","system volume information",
        "recovery","perflogs","boot","efi","msocache","intel","amd","nvidia","realtek","drivers","driverstore","inf","fonts",
        "assembly","servicing","winsxs","installer","prefetch","logs","software","hardware","sam","security","setup","wow6432node"
    };

    private static readonly HashSet<string> GenericLeafDirs = new(StringComparer.OrdinalIgnoreCase)
    {
        "application","app","bin","program","programs","x64","x86","current","release","debug","lib","libs","data","files",
        "install","installed","setup","runtime","engine","client","launcher","game","games","content","resources","assets",
        "common","shared","tools","win64","win32","amd64","build","dist","src","source","core","main","root","home"
    };

    private static readonly Regex VersionWord = new(@"^v?\d+([._-]\d+)*$", RegexOptions.Compiled);
    private static readonly Regex GenericExe = new(@"^(unins\d*|uninst(all)?(er)?|un_a|au_|setup|install(er)?|msiexec|rundll32|cmd|powershell|wscript|cscript|explorer|iexplore|remove|helper|update(r)?|launcher|crash(reporter|handler|pad)?|vcredist.*|dxsetup|oalinst|redist|elevate|elevation|service|daemon)$", RegexOptions.Compiled | RegexOptions.IgnoreCase);

    private LeftoverScanner(InstalledApp app, IProgress<string>? progress, CancellationToken ct)
    {
        _app = app;
        _progress = progress;
        _ct = ct;
    }

    public static Task<List<LeftoverItem>> ScanAsync(InstalledApp app, IProgress<string>? progress, CancellationToken ct)
        => Task.Run(() => new LeftoverScanner(app, progress, ct).Run(), ct);

    // ------------------------------------------------------------------------------------------------

    // ------------------------------------------------------------------------------------------------ outros programas instalados

    private sealed record OtherProgram(string KeyPath, string KeyName, string DisplayName, string InstallDir, string UninstallString);

    /// <summary>Entradas de desinstalação de OUTROS programas instalados: nunca são resquícios deste.</summary>
    private readonly HashSet<string> _otherUninstallKeys = new(StringComparer.OrdinalIgnoreCase);
    private readonly List<OtherProgram> _otherPrograms = [];
    /// <summary>Pastas de instalação de outros programas (existentes e específicas o bastante).</summary>
    private readonly List<string> _otherInstallDirs = [];

    private static readonly string[] UninstallRootsAll =
    [
        @"HKEY_LOCAL_MACHINE\SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall",
        @"HKEY_LOCAL_MACHINE\SOFTWARE\WOW6432Node\Microsoft\Windows\CurrentVersion\Uninstall",
        @"HKEY_CURRENT_USER\Software\Microsoft\Windows\CurrentVersion\Uninstall",
        @"HKEY_CURRENT_USER\Software\WOW6432Node\Microsoft\Windows\CurrentVersion\Uninstall",
    ];

    private void CollectOtherPrograms()
    {
        var myName = Norm(_app.Name);
        foreach (var root in UninstallRootsAll)
        {
            using var k = RegistryPath.Open(root);
            foreach (var child in RegistryPath.SafeSubKeyNames(k))
            {
                var full = root + "\\" + child;
                if (full.Equals(_app.RegistryKey, StringComparison.OrdinalIgnoreCase)) continue;
                using var ck = k!.OpenSubKey(child);
                var dn = RegistryPath.ReadString(ck, "DisplayName").Trim();
                if (dn.Length == 0 || Norm(dn) == myName) continue; // órfã ou duplicata do próprio programa
                var dir = NormalizePath(RegistryPath.ReadString(ck, "InstallLocation"));
                if (dir.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)) dir = NormalizePath(Path.GetDirectoryName(dir) ?? "");
                _otherUninstallKeys.Add(full);
                _otherPrograms.Add(new OtherProgram(full, child, dn, dir, RegistryPath.ReadString(ck, "UninstallString")));
                if (dir.Length > 0 && Depth(dir) >= 2 && !IsProtectedPath(dir) && Directory.Exists(dir)
                    && !_otherInstallDirs.Contains(dir, StringComparer.OrdinalIgnoreCase))
                    _otherInstallDirs.Add(dir);
            }
        }
    }

    /// <summary>Remove GUIDs que também identificam outros programas instalados (ex.: NVIDIA usa o mesmo GUID em todos os pacotes).</summary>
    private void DropSharedGuids()
    {
        var shared = _guids.Where(g => g.Length >= 32 && _otherPrograms.Any(p =>
            p.KeyName.Contains(g, StringComparison.OrdinalIgnoreCase) ||
            p.UninstallString.Contains(g, StringComparison.OrdinalIgnoreCase) ||
            p.InstallDir.Contains(g, StringComparison.OrdinalIgnoreCase))).ToList();
        if (shared.Count == 0) return;
        var users = _otherPrograms.Where(p => shared.Any(g => p.KeyName.Contains(g, StringComparison.OrdinalIgnoreCase) || p.UninstallString.Contains(g, StringComparison.OrdinalIgnoreCase)))
            .Select(p => p.DisplayName).Distinct().Take(6);
        Log.Warn("Código de produto compartilhado com outros programas instalados (" + string.Join(", ", users) + "); não será usado como evidência.");
        foreach (var g in shared)
        {
            _guids.Remove(g);
            _guids.Remove(g.Trim('{', '}'));
            _guids.Remove("{" + g.Trim('{', '}') + "}");
        }
    }

    private HashSet<string>? _otherNames;

    /// <summary>Nomes limpos (sem versão) dos outros programas instalados, sem os que coincidem com este.</summary>
    private HashSet<string> OtherNames()
    {
        if (_otherNames is not null) return _otherNames;
        var set = new HashSet<string>(StringComparer.Ordinal);
        foreach (var p in _otherPrograms)
        {
            var clean = string.Join(" ", Norm(Regex.Replace(p.DisplayName, @"\([^)]*\)|\[[^\]]*\]", " "))
                .Split(' ', StringSplitOptions.RemoveEmptyEntries).Where(w => !VersionWord.IsMatch(w) && !IsBitness(w)));
            if (clean.Length < 4 || _strong.Contains(clean) || _strong.Contains(clean.Replace(" ", ""))) continue;
            set.Add(clean);
            set.Add(clean.Replace(" ", ""));
        }
        return _otherNames = set;
    }

    private bool IsOtherProgramName(string n, string ns)
    {
        var others = OtherNames();
        if (others.Contains(n) || others.Contains(ns)) return true;
        // começa com o nome de outro programa ("zumbi app data", "zumbiapp_cache")
        return others.Any(o => o.Length >= 6 && !o.Contains(' ') && ns.StartsWith(o, StringComparison.Ordinal)
                               && !_strong.Any(s => s.Replace(" ", "").Length >= o.Length && ns.StartsWith(s.Replace(" ", ""), StringComparison.Ordinal)));
    }

    private bool IsInsideOwnHints(string path)
        => _pathHints.Any(h => path.Equals(h, StringComparison.OrdinalIgnoreCase) || path.StartsWith(h + "\\", StringComparison.OrdinalIgnoreCase));

    /// <summary>Verdadeiro se o caminho é (ou contém, ou está dentro de) a pasta de outro programa instalado.</summary>
    private bool BelongsToOtherProgram(string path, out string owner)
    {
        owner = "";
        var p = path.TrimEnd('\\');
        var pIsOurs = IsInsideOwnHints(p);
        foreach (var d in _otherInstallDirs)
        {
            if (_pathHints.Any(h => h.Equals(d, StringComparison.OrdinalIgnoreCase))) continue; // a mesma pasta é registrada pelos dois
            var inside = p.Equals(d, StringComparison.OrdinalIgnoreCase) || p.StartsWith(d + "\\", StringComparison.OrdinalIgnoreCase);
            // apagar uma pasta que CONTÉM outro programa instalado o quebraria, mesmo que a pasta seja deste programa
            var ancestor = d.StartsWith(p + "\\", StringComparison.OrdinalIgnoreCase);
            if (!ancestor && !(inside && !pIsOurs)) continue;
            owner = _otherPrograms.FirstOrDefault(o => o.InstallDir.Equals(d, StringComparison.OrdinalIgnoreCase))?.DisplayName ?? d;
            return true;
        }
        return false;
    }

    /// <summary>Verdadeiro se um comando/valor aponta para a pasta de outro programa e não para a deste.</summary>
    private bool PointsToOtherProgram(string text)
    {
        if (string.IsNullOrEmpty(text) || ContainsPathHint(text, out _)) return false;
        var t = text.ToLowerInvariant().Replace('/', '\\');
        return _otherInstallDirs.Any(d => !IsInsideOwnHints(d) && t.Contains(d.ToLowerInvariant()));
    }

    private List<LeftoverItem> Run()
    {
        CollectOtherPrograms();
        BuildTokens();
        DropSharedGuids();
        Log.Info("Tokens de busca para '" + _app.Name + "': fortes=[" + string.Join(", ", _strong) + "] médios=[" + string.Join(", ", _medium) + "] fracos=[" + string.Join(", ", _weak) + "] exes=[" + string.Join(", ", _exeNames) + "] caminhos=[" + string.Join(", ", _pathHints) + "]");

        Step(L.T("Verificando pastas de instalação…"), AddInstallLocations);
        Step(L.T("Varrendo Program Files, ProgramData e AppData…"), ScanFileSystem);
        Step(L.T("Varrendo atalhos (Área de trabalho, Menu Iniciar, Inicializar)…"), ScanShortcuts);
        Step("Varrendo o registro (Software, Classes, App Paths, Run)…", ScanRegistry);
        Step(L.T("Varrendo registros COM (CLSID)…"), ScanComServers);
        Step(L.T("Varrendo serviços do Windows…"), ScanServices);
        Step(L.T("Varrendo tarefas agendadas…"), ScanScheduledTasks);
        Step(L.T("Verificando variável de ambiente PATH…"), ScanPathVariable);
        Step(L.T("Calculando tamanhos…"), ComputeSizes);

        return Finalize();
    }

    private void Step(string label, Action action)
    {
        _ct.ThrowIfCancellationRequested();
        _progress?.Report(label);
        try { action(); }
        catch (OperationCanceledException) { throw; }
        catch (Exception ex) { Log.Error("Etapa falhou: " + label, ex); }
    }

    // ------------------------------------------------------------------------------------------------ tokens

    private static string Norm(string s)
    {
        var sb = new StringBuilder(s.Length);
        var lastSpace = true;
        foreach (var ch in s.ToLowerInvariant())
        {
            if (char.IsLetterOrDigit(ch) || ch == '+' || ch == '#')
            {
                sb.Append(ch);
                lastSpace = false;
            }
            else if (!lastSpace)
            {
                sb.Append(' ');
                lastSpace = true;
            }
        }
        return sb.ToString().Trim();
    }

    private static bool IsBitness(string w) => w is "x64" or "x86" or "64" or "32" or "bit" or "bits" or "64bit" or "32bit" or "amd64" or "arm64" or "win64" or "win32";

    private void AddStrong(string token)
    {
        var t = Norm(token);
        if (t.Length < 3 || StopWords.Contains(t) || ProtectedNames.Contains(t) || VersionWord.IsMatch(t)) return;
        _strong.Add(t);
    }

    private void AddMedium(string token)
    {
        var t = Norm(token);
        if (t.Length < 4 || StopWords.Contains(t) || ProtectedNames.Contains(t) || VersionWord.IsMatch(t) || _weak.Contains(t)) return;
        if (_strong.Contains(t)) return;
        _medium.Add(t);
    }

    private void BuildTokens()
    {
        // ---- fabricante (fraco) ----
        var publisherWords = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        if (_app.Publisher.Length > 0 && !_app.IsMicrosoft)
        {
            var pw = Norm(_app.Publisher).Split(' ', StringSplitOptions.RemoveEmptyEntries)
                .Where(w => !StopWords.Contains(w) && !VersionWord.IsMatch(w)).ToList();
            foreach (var w in pw) publisherWords.Add(w);
            var joined = string.Join(" ", pw);
            if (joined.Length >= 3 && !ProtectedNames.Contains(joined)) _weak.Add(joined);
            if (joined.Contains(' ') && joined.Replace(" ", "").Length >= 3) _weak.Add(joined.Replace(" ", ""));
            foreach (var w in pw.Where(w => w.Length >= 3 && !ProtectedNames.Contains(w))) _weak.Add(w);
            var rawPublisher = Norm(_app.Publisher);
            if (rawPublisher.Length >= 3 && !ProtectedNames.Contains(rawPublisher)) _weak.Add(rawPublisher);
        }

        // ---- nome do programa ----
        var rawName = Norm(_app.Name);
        var nameNoParens = Norm(Regex.Replace(_app.Name, @"\([^)]*\)|\[[^\]]*\]", " "));
        var words = nameNoParens.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        var cleanWords = words.Where(w => !VersionWord.IsMatch(w) && !IsBitness(w) && w != "version" && w != "versao").ToList();
        var cleanName = string.Join(" ", cleanWords);

        AddStrong(rawName);
        AddStrong(cleanName);
        if (cleanName.Contains(' ')) AddStrong(cleanName.Replace(" ", ""));

        // nome sem o fabricante na frente ("Google Chrome" -> "Chrome")
        var withoutPublisher = string.Join(" ", cleanWords.Where(w => !publisherWords.Contains(w)));
        if (withoutPublisher.Length >= 4 && withoutPublisher != cleanName) AddStrong(withoutPublisher);

        foreach (var w in cleanWords.Where(w => !publisherWords.Contains(w))) AddMedium(w);

        // ---- Microsoft Store ----
        if (_app.Kind == AppKind.StoreApp)
        {
            if (_app.PackageFamilyName.Length > 0) _strong.Add(_app.PackageFamilyName.ToLowerInvariant());
            if (_app.PackageFullName.Length > 0) _strong.Add(_app.PackageFullName.ToLowerInvariant());
            if (_app.PackageName.Length > 0)
            {
                _strong.Add(_app.PackageName.ToLowerInvariant());
                var last = _app.PackageName.Contains('.') ? _app.PackageName[(_app.PackageName.LastIndexOf('.') + 1)..] : _app.PackageName;
                AddStrong(last);
            }
        }

        // ---- GUID / código do produto ----
        if (_app.ProductCode.Length > 0)
        {
            _guids.Add(_app.ProductCode.ToLowerInvariant());
            _guids.Add(_app.ProductCode.Trim('{', '}').ToLowerInvariant());
        }
        foreach (Match m in InstalledAppsService.GuidRegex().Matches(_app.UninstallString + " " + _app.RegistryKey))
            if (!_guids.Contains(m.Value.ToLowerInvariant())) { _guids.Add(m.Value.ToLowerInvariant()); _guids.Add(m.Value.Trim('{', '}').ToLowerInvariant()); }

        // ---- executáveis ----
        foreach (var cmd in new[] { _app.UninstallString, _app.QuietUninstallString, _app.DisplayIcon })
        {
            if (cmd.Length == 0) continue;
            var (exe, _) = cmd == _app.DisplayIcon ? (IconExtractor.ParseIconSpec(cmd).File, "") : CommandLine.Split(Environment.ExpandEnvironmentVariables(cmd));
            RegisterExe(exe);
        }

        // ---- pasta de instalação ----
        var install = NormalizePath(_app.InstallLocation);
        if (install.Length > 0 && IsUsefulHint(install))
        {
            _pathHints.Add(install);
            var leaf = Path.GetFileName(install);
            var parent = Path.GetDirectoryName(install) ?? "";
            if (GenericLeafDirs.Contains(leaf) && parent.Length > 3)
            {
                var parentLeaf = Path.GetFileName(parent);
                if (!_weak.Contains(Norm(parentLeaf))) AddStrong(parentLeaf);
            }
            else if (!_weak.Contains(Norm(leaf)))
            {
                AddStrong(leaf);
            }

            if (Directory.Exists(install))
            {
                try
                {
                    foreach (var exe in Directory.EnumerateFiles(install, "*.exe", SearchOption.TopDirectoryOnly).Take(25))
                        RegisterExe(exe, addHintDir: false);
                }
                catch { }
            }
        }

        // nunca deixar o fabricante virar token forte/médio
        foreach (var w in _weak) { _strong.Remove(w); _medium.Remove(w); }
    }

    private static readonly HashSet<string> SharedToolExes = new(StringComparer.OrdinalIgnoreCase)
    {
        "ffmpeg","ffprobe","ffplay","node","python","pythonw","java","javaw","7z","7za","7zg","curl","wget","git","openssl","msedge",
        "chrome","electron","dotnet","powershell","pwsh","cmd","conhost","vlc","mpv","yt-dlp","youtube-dl","aria2c","notepad++","notepad",
        "nwjs","nw","chromedriver","msedgewebview2","webview2","createdump","apphost","singlefilehost","vcredist_x64","vcredist_x86"
    };

    /// <summary>Exes cujo nome vale só para comparação exata de nomes (não para busca de texto em valores de registro).</summary>
    private readonly HashSet<string> _nameOnlyExes = new(StringComparer.OrdinalIgnoreCase);

    private void RegisterExe(string exe, bool addHintDir = true)
    {
        if (string.IsNullOrWhiteSpace(exe)) return;
        exe = Environment.ExpandEnvironmentVariables(exe.Trim().Trim('"'));
        if (!exe.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)) return;
        var baseName = Path.GetFileNameWithoutExtension(exe);
        if (baseName.Length < 3 || GenericExe.IsMatch(baseName)) return;

        var fromInstallDir = !addHintDir;
        if (fromInstallDir)
        {
            if (SharedToolExes.Contains(baseName)) return;
            // exe da pasta de instalação só vira token de texto se o nome tiver relação com o programa
            var n = Norm(baseName).Replace(" ", "");
            var related = _strong.Any(s => { var c = s.Replace(" ", ""); return c.Length >= 3 && (n.Contains(c) || c.Contains(n)); })
                          || _medium.Any(m => n.Contains(m) || m.Contains(n));
            if (!related)
            {
                _nameOnlyExes.Add(baseName.ToLowerInvariant() + ".exe");
                return;
            }
        }

        _exeNames.Add(baseName.ToLowerInvariant() + ".exe");
        AddStrong(baseName);

        if (!addHintDir || !Path.IsPathRooted(exe)) return;
        var dir = NormalizePath(Path.GetDirectoryName(exe) ?? "");
        if (dir.Length > 0 && IsUsefulHint(dir) && !_pathHints.Contains(dir, StringComparer.OrdinalIgnoreCase)
            && !dir.StartsWith(Temp, StringComparison.OrdinalIgnoreCase))
            _pathHints.Add(dir);
    }

    private static string NormalizePath(string p)
    {
        if (string.IsNullOrWhiteSpace(p)) return "";
        try
        {
            p = Environment.ExpandEnvironmentVariables(p.Trim().Trim('"'));
            if (!Path.IsPathRooted(p)) return "";
            return Path.GetFullPath(p).TrimEnd('\\');
        }
        catch { return ""; }
    }

    private static int Depth(string path) => path.TrimEnd('\\').Count(c => c == '\\');

    private static bool IsUsefulHint(string path)
    {
        if (path.Length < 4 || IsProtectedPath(path)) return false;
        if (path.StartsWith(WindowsDir, StringComparison.OrdinalIgnoreCase)) return false;
        return Depth(path) >= 1;
    }

    private static bool IsProtectedPath(string path)
    {
        var p = path.TrimEnd('\\');
        string[] exact =
        [
            SystemDrive.TrimEnd('\\'), WindowsDir, ProgramFiles, ProgramFilesX86, ProgramData, LocalAppData, RoamingAppData, UserProfile, LocalLow, Temp,
            Path.Combine(UserProfile, "AppData"), Path.Combine(SystemDrive, "Users"), Path.Combine(SystemDrive, "Users", "Public"),
            Environment.GetFolderPath(Environment.SpecialFolder.Desktop), Environment.GetFolderPath(Environment.SpecialFolder.CommonDesktopDirectory),
            Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments), Environment.GetFolderPath(Environment.SpecialFolder.CommonDocuments),
            Environment.GetFolderPath(Environment.SpecialFolder.Programs), Environment.GetFolderPath(Environment.SpecialFolder.CommonPrograms),
            Environment.GetFolderPath(Environment.SpecialFolder.StartMenu), Environment.GetFolderPath(Environment.SpecialFolder.CommonStartMenu),
            Environment.GetFolderPath(Environment.SpecialFolder.Startup), Environment.GetFolderPath(Environment.SpecialFolder.CommonStartup),
            Path.Combine(ProgramFiles, "Common Files"), Path.Combine(ProgramFilesX86, "Common Files"), Path.Combine(ProgramFiles, "WindowsApps"),
            Path.Combine(LocalAppData, "Programs"), Path.Combine(LocalAppData, "Packages"), Path.Combine(LocalAppData, "Microsoft"),
            Path.Combine(RoamingAppData, "Microsoft"), Path.Combine(ProgramData, "Microsoft"), Path.Combine(ProgramFiles, "Microsoft"),
            Path.Combine(LocalAppData, "VirtualStore")
        ];
        foreach (var e in exact)
            if (e.Length > 0 && p.Equals(e.TrimEnd('\\'), StringComparison.OrdinalIgnoreCase)) return true;

        if (p.StartsWith(WindowsDir + "\\", StringComparison.OrdinalIgnoreCase)) return true;
        if (p.StartsWith(Path.Combine(ProgramFiles, "WindowsApps") + "\\", StringComparison.OrdinalIgnoreCase)) return true;
        if (p.Length <= 3) return true;
        return false;
    }

    // ------------------------------------------------------------------------------------------------ matching

    private (Confidence Conf, string Reason)? MatchName(string rawName)
    {
        if (string.IsNullOrWhiteSpace(rawName)) return null;
        var lower = rawName.ToLowerInvariant();
        foreach (var g in _guids)
            if (lower.Contains(g)) return (Confidence.High, L.T("Contém o código do produto ") + _app.ProductCode);

        var n = Norm(rawName);
        if (n.Length < 3 || ProtectedNames.Contains(n)) return null;
        var ns = n.Replace(" ", "");

        foreach (var s in _strong)
        {
            if (n == s || ns == s.Replace(" ", "")) return (Confidence.High, L.T("Nome idêntico ao do programa (\"") + s + "\")");
        }
        // nome de OUTRO programa instalado ("Zumbi App" quando o alvo é "Zumbi Cast"): não é deste
        if (IsOtherProgramName(n, ns)) return null;
        if (_exeNames.Contains(lower) || _exeNames.Contains(lower + ".exe"))
            return (Confidence.High, L.T("Nome do executável do programa"));
        if (_nameOnlyExes.Contains(lower) || _nameOnlyExes.Contains(lower + ".exe"))
            return (Confidence.Medium, L.T("Nome de um executável da pasta de instalação"));

        if (_medium.Contains(n) || _medium.Contains(ns)) return (Confidence.Medium, "Nome corresponde a \"" + n + "\"");

        foreach (var s in _strong)
        {
            var compact = s.Replace(" ", "");
            if (compact.Length >= 5 && ns.Contains(compact)) return (Confidence.Low, L.T("Nome contém \"") + s + "\"");
        }
        var words = n.Split(' ');
        if (words.Length <= 4)
            foreach (var w in words)
                if (_medium.Contains(w)) return (Confidence.Low, L.T("Nome contém a palavra \"") + w + "\"");

        return null;
    }

    private bool IsWeakName(string rawName)
    {
        var n = Norm(rawName);
        return n.Length >= 3 && (_weak.Contains(n) || _weak.Contains(n.Replace(" ", "")));
    }

    private bool ContainsPathHint(string text, out string hint)
    {
        hint = "";
        if (string.IsNullOrEmpty(text)) return false;
        var t = text.ToLowerInvariant().Replace('/', '\\').Replace("\\\\", "\\");
        foreach (var h in _pathHints)
        {
            var hl = h.ToLowerInvariant();
            if (t.Contains(hl)) { hint = h; return true; }
        }
        return false;
    }

    private bool ContainsExeName(string text, out string exe)
    {
        exe = "";
        if (string.IsNullOrEmpty(text)) return false;
        if (PointsToOtherProgram(text)) return false; // mesmo nome de exe, mas de outro programa instalado
        var t = text.ToLowerInvariant();
        foreach (var e in _exeNames)
        {
            var idx = t.IndexOf(e, StringComparison.Ordinal);
            if (idx < 0) continue;
            // precisa estar em borda de caminho/palavra: "\chrome.exe" ou início de string
            if (idx == 0 || !char.IsLetterOrDigit(t[idx - 1])) { exe = e; return true; }
        }
        return false;
    }

    private static Confidence Cap(Confidence c, Confidence cap) => (Confidence)Math.Max((int)c, (int)cap);

    private void Add(LeftoverKind kind, string path, Confidence conf, string reason, string valueName = "", bool moved = false)
    {
        if (string.IsNullOrWhiteSpace(path)) return;
        if (kind is LeftoverKind.Folder or LeftoverKind.File or LeftoverKind.Shortcut && IsProtectedPath(path)) return;
        if (kind is LeftoverKind.Folder or LeftoverKind.File && !moved && (MoveFolderService.IsInsideMoved(path) || MoveFolderService.HoldsMoved(path)))
        {
            Log.Info("Ignorado (guarda programas movidos de disco): " + path);
            return;
        }
        if (kind is LeftoverKind.Folder or LeftoverKind.File && BelongsToOtherProgram(path, out var owner))
        {
            Log.Info("Ignorado (pertence a outro programa instalado: " + owner + "): " + path);
            return;
        }
        // atalho deixado por Mover de disco: o que ocupa espaço é a pasta para onde ele leva, e o atalho sai junto com ela
        if (kind == LeftoverKind.Folder && MoveFolderService.TargetOfLink(path) is { } target)
        {
            path = target;
            reason = L.T("Arquivos deste programa que você moveu de disco");
        }
        if (kind == LeftoverKind.RegistryKey && _otherUninstallKeys.Contains(path.TrimEnd('\\'))) return;
        var item = new LeftoverItem { Kind = kind, Path = path, ValueName = valueName, Confidence = conf, Reason = reason };
        if (_items.TryGetValue(item.Key, out var existing))
        {
            if (conf < existing.Confidence)
                _items[item.Key] = item; // mantém a classificação mais confiante
            return;
        }
        _items[item.Key] = item;
    }

    // ------------------------------------------------------------------------------------------------ file system

    private void AddInstallLocations()
    {
        var install = NormalizePath(_app.InstallLocation);
        if (install.Length > 0 && Directory.Exists(install) && IsUsefulHint(install))
            Add(LeftoverKind.Folder, install, Confidence.High, L.T("Pasta de instalação registrada pelo programa"));

        foreach (var hint in _pathHints)
            if (Directory.Exists(hint) && !hint.Equals(install, StringComparison.OrdinalIgnoreCase)
                && !hint.StartsWith(Temp, StringComparison.OrdinalIgnoreCase))
                Add(LeftoverKind.Folder, hint, Confidence.High, L.T("Pasta do desinstalador/executável do programa"));

        AddMovedFiles(install);

        if (_app.Kind == AppKind.StoreApp && _app.PackageFamilyName.Length > 0)
        {
            var pkg = Path.Combine(LocalAppData, "Packages", _app.PackageFamilyName);
            if (Directory.Exists(pkg)) Add(LeftoverKind.Folder, pkg, Confidence.High, L.T("Dados locais do pacote da Microsoft Store"));
        }
    }

    /// <summary>Programa levado para outro disco pela página Mover de disco: o desinstalador costuma tirar só o atalho.</summary>
    private void AddMovedFiles(string install)
    {
        if (install.Length == 0 || Depth(install) < 1) return;
        foreach (var (source, path) in MoveFolderService.FilesOf(install))
        {
            // a pasta movida pode guardar mais de um programa; o endereço antigo diz de quem é, mesmo se o atalho já saiu
            if (_otherPrograms.Any(o => o.InstallDir.Length > 0 && !o.InstallDir.Equals(install, StringComparison.OrdinalIgnoreCase) && DiskService.IsUnder(o.InstallDir, source))) continue;
            Add(LeftoverKind.Folder, path, Confidence.High, L.T("Arquivos deste programa que você moveu de disco"), moved: true);
        }
    }

    /// <param name="ExactOnly">Na raiz de unidades só vale nome idêntico: "D:\SteamLibrary" não é resquício de "Steam".</param>
    private sealed record FsRoot(string Path, bool AllowWeak, Confidence Cap, bool ExactOnly = false);

    private IEnumerable<FsRoot> FileRoots()
    {
        yield return new FsRoot(ProgramFiles, true, Confidence.High);
        yield return new FsRoot(ProgramFilesX86, true, Confidence.High);
        yield return new FsRoot(ProgramData, true, Confidence.High);
        yield return new FsRoot(LocalAppData, true, Confidence.High);
        yield return new FsRoot(RoamingAppData, true, Confidence.High);
        yield return new FsRoot(LocalLow, true, Confidence.High);
        yield return new FsRoot(Path.Combine(LocalAppData, "Programs"), true, Confidence.High);
        yield return new FsRoot(Path.Combine(LocalAppData, "Packages"), false, Confidence.High);
        yield return new FsRoot(Path.Combine(LocalAppData, "VirtualStore", "Program Files"), true, Confidence.High);
        yield return new FsRoot(Path.Combine(LocalAppData, "VirtualStore", "Program Files (x86)"), true, Confidence.High);
        yield return new FsRoot(Path.Combine(LocalAppData, "VirtualStore", "ProgramData"), true, Confidence.High);
        yield return new FsRoot(Path.Combine(LocalAppData, "Microsoft", "Windows", "INetCache"), false, Confidence.Low);
        yield return new FsRoot(Path.Combine(ProgramData, "Package Cache"), false, Confidence.Low);
        yield return new FsRoot(Temp, false, Confidence.Medium);
        yield return new FsRoot(UserProfile, false, Confidence.Medium);
        yield return new FsRoot(Path.Combine(UserProfile, "Saved Games"), true, Confidence.Low);
        yield return new FsRoot(Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments), true, Confidence.Low);
        yield return new FsRoot(Environment.GetFolderPath(Environment.SpecialFolder.CommonDocuments), true, Confidence.Low);
        yield return new FsRoot(Environment.GetFolderPath(Environment.SpecialFolder.CommonPrograms), true, Confidence.High);
        yield return new FsRoot(Environment.GetFolderPath(Environment.SpecialFolder.Programs), true, Confidence.High);
        yield return new FsRoot(Environment.GetFolderPath(Environment.SpecialFolder.CommonDesktopDirectory), false, Confidence.High);
        yield return new FsRoot(Environment.GetFolderPath(Environment.SpecialFolder.Desktop), false, Confidence.High);
        yield return new FsRoot(SystemDrive, false, Confidence.Medium, ExactOnly: true);
        foreach (var drive in DriveInfo.GetDrives().Where(d => d.DriveType == DriveType.Fixed && d.IsReady))
        {
            var root = drive.RootDirectory.FullName;
            if (root.Equals(SystemDrive, StringComparison.OrdinalIgnoreCase)) continue;
            yield return new FsRoot(root, false, Confidence.Medium, ExactOnly: true);
            foreach (var sub in new[] { "Program Files", "Program Files (x86)", "Programas", "Games", "Jogos", "Apps", "Software", "Tools" })
                yield return new FsRoot(Path.Combine(root, sub), true, Confidence.Medium);
        }
    }

    private static IEnumerable<string> SafeDirs(string path)
    {
        try { return Directory.Exists(path) ? Directory.EnumerateDirectories(path) : []; } catch { return []; }
    }

    private static IEnumerable<string> SafeFiles(string path)
    {
        try { return Directory.Exists(path) ? Directory.EnumerateFiles(path) : []; } catch { return []; }
    }

    private void ScanFileSystem()
    {
        var done = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var root in FileRoots())
        {
            _ct.ThrowIfCancellationRequested();
            if (root.Path.Length == 0 || !done.Add(root.Path.TrimEnd('\\')) || !Directory.Exists(root.Path)) continue;
            ScanDirectoryLevel(root);
        }
    }

    private void ScanDirectoryLevel(FsRoot root)
    {
        foreach (var dir in SafeDirs(root.Path))
        {
            _ct.ThrowIfCancellationRequested();
            var name = Path.GetFileName(dir);
            if (ProtectedNames.Contains(name) && !_strong.Contains(Norm(name))) continue;
            if (IsProtectedPath(dir)) continue;

            var m = MatchName(name);
            if (m is not null)
            {
                if (root.ExactOnly && m.Value.Conf == Confidence.Low) continue;
                Add(LeftoverKind.Folder, dir, Cap(m.Value.Conf, root.Cap), m.Value.Reason);
                continue;
            }

            if (root.AllowWeak && IsWeakName(name))
                ScanPublisherFolder(dir, root.Cap);
        }

        foreach (var file in SafeFiles(root.Path))
        {
            _ct.ThrowIfCancellationRequested();
            var ext = Path.GetExtension(file);
            if (ext.Equals(".lnk", StringComparison.OrdinalIgnoreCase) || ext.Equals(".url", StringComparison.OrdinalIgnoreCase)) continue; // atalhos têm varredura própria
            var m = MatchName(Path.GetFileNameWithoutExtension(file));
            if (m is null || (root.ExactOnly && m.Value.Conf == Confidence.Low)) continue;
            Add(LeftoverKind.File, file, Cap(m.Value.Conf, root.Cap), m.Value.Reason);
        }
    }

    /// <summary>Pasta com o nome do fabricante: só interessa o que dentro dela pertence ao programa.</summary>
    private void ScanPublisherFolder(string publisherDir, Confidence cap)
    {
        var children = SafeDirs(publisherDir).Concat(SafeFiles(publisherDir)).ToList();
        var matched = 0;
        foreach (var child in children)
        {
            var isDir = Directory.Exists(child);
            if (!isDir)
            {
                var ext = Path.GetExtension(child);
                if (ext.Equals(".lnk", StringComparison.OrdinalIgnoreCase) || ext.Equals(".url", StringComparison.OrdinalIgnoreCase))
                {
                    // atalhos têm varredura própria; aqui só contam para saber se a pasta ficará vazia
                    if (MatchName(Path.GetFileNameWithoutExtension(child)) is not null) matched++;
                    continue;
                }
            }
            var m = MatchName(isDir ? Path.GetFileName(child) : Path.GetFileNameWithoutExtension(child));
            if (m is null) continue;
            matched++;
            Add(isDir ? LeftoverKind.Folder : LeftoverKind.File, child, Cap(m.Value.Conf, cap), m.Value.Reason + L.T(" (dentro da pasta do fabricante)"));
        }
        if (children.Count == 0)
            Add(LeftoverKind.Folder, publisherDir, Confidence.Low, L.T("Pasta vazia com o nome do fabricante"));
        else if (matched > 0 && matched == children.Count)
            Add(LeftoverKind.Folder, publisherDir, Confidence.Low, L.T("Pasta do fabricante ficará vazia após a remoção"));
    }

    // ------------------------------------------------------------------------------------------------ shortcuts

    private void ScanShortcuts()
    {
        string[] roots =
        [
            Environment.GetFolderPath(Environment.SpecialFolder.Desktop),
            Environment.GetFolderPath(Environment.SpecialFolder.CommonDesktopDirectory),
            Environment.GetFolderPath(Environment.SpecialFolder.Programs),
            Environment.GetFolderPath(Environment.SpecialFolder.CommonPrograms),
            Environment.GetFolderPath(Environment.SpecialFolder.Startup),
            Environment.GetFolderPath(Environment.SpecialFolder.CommonStartup),
            Path.Combine(RoamingAppData, "Microsoft", "Internet Explorer", "Quick Launch"),
        ];

        dynamic? shell = null;
        try
        {
            var t = Type.GetTypeFromProgID("WScript.Shell");
            if (t is not null) shell = Activator.CreateInstance(t);
        }
        catch { }

        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var root in roots.Where(r => r.Length > 0 && seen.Add(r)))
            ScanShortcutDir(root, shell, 0);
    }

    private void ScanShortcutDir(string dir, dynamic? shell, int depth)
    {
        if (depth > 4 || !Directory.Exists(dir)) return;
        _ct.ThrowIfCancellationRequested();

        foreach (var file in SafeFiles(dir))
        {
            var ext = Path.GetExtension(file);
            if (!ext.Equals(".lnk", StringComparison.OrdinalIgnoreCase) && !ext.Equals(".url", StringComparison.OrdinalIgnoreCase)) continue;

            string target = "";
            if (shell is not null && ext.Equals(".lnk", StringComparison.OrdinalIgnoreCase))
            {
                try { target = (string)shell.CreateShortcut(file).TargetPath ?? ""; } catch { }
            }
            if (PointsToOtherProgram(target)) continue; // atalho de outro programa instalado

            var m = MatchName(Path.GetFileNameWithoutExtension(file));
            if (m is not null) { Add(LeftoverKind.Shortcut, file, m.Value.Conf, m.Value.Reason); continue; }
            if (target.Length == 0) continue;
            if (ContainsPathHint(target, out _)) Add(LeftoverKind.Shortcut, file, Confidence.High, L.T("Atalho aponta para a pasta do programa"));
            else if (ContainsExeName(target, out var exe)) Add(LeftoverKind.Shortcut, file, Confidence.High, L.T("Atalho aponta para ") + exe);
        }

        foreach (var sub in SafeDirs(dir))
        {
            var name = Path.GetFileName(sub);
            var m = MatchName(name);
            if (m is not null && depth >= 0 && !IsProtectedPath(sub))
            {
                Add(LeftoverKind.Folder, sub, m.Value.Conf, m.Value.Reason + L.T(" (pasta do Menu Iniciar)"));
                continue;
            }
            ScanShortcutDir(sub, shell, depth + 1);
        }
    }

    // ------------------------------------------------------------------------------------------------ registry

    private const string HKLM = "HKEY_LOCAL_MACHINE";
    private const string HKCU = "HKEY_CURRENT_USER";

    private void ScanRegistry()
    {
        // Raízes "Software": nomes de chaves filhas (com descida em pasta de fabricante)
        foreach (var root in new[]
                 {
                     HKCU + @"\Software", HKLM + @"\SOFTWARE", HKLM + @"\SOFTWARE\WOW6432Node",
                     HKCU + @"\Software\Classes", HKLM + @"\SOFTWARE\Classes", HKLM + @"\SOFTWARE\Classes\WOW6432Node",
                     HKCU + @"\Software\Classes\VirtualStore\MACHINE\SOFTWARE", HKCU + @"\Software\Classes\VirtualStore\MACHINE\SOFTWARE\WOW6432Node",
                 })
            ScanRegistryChildren(root, allowWeak: true, cap: Confidence.High, checkShellCommands: root.EndsWith("Classes", StringComparison.OrdinalIgnoreCase) || root.EndsWith(@"Classes\WOW6432Node", StringComparison.OrdinalIgnoreCase));

        // Chaves cujos filhos são nomes de executáveis
        foreach (var root in new[]
                 {
                     HKCU + @"\Software\Classes\Applications", HKLM + @"\SOFTWARE\Classes\Applications",
                     HKLM + @"\SOFTWARE\Microsoft\Windows\CurrentVersion\App Paths", HKLM + @"\SOFTWARE\WOW6432Node\Microsoft\Windows\CurrentVersion\App Paths",
                     HKCU + @"\Software\Microsoft\Windows\CurrentVersion\App Paths",
                     HKLM + @"\SOFTWARE\Microsoft\Windows NT\CurrentVersion\Image File Execution Options",
                     HKLM + @"\SOFTWARE\Microsoft\Tracing", HKLM + @"\SOFTWARE\WOW6432Node\Microsoft\Tracing",
                     HKCU + @"\Software\Microsoft\Windows NT\CurrentVersion\AppCompatFlags\Compatibility Assistant\Persisted",
                 })
            ScanRegistryChildren(root, allowWeak: false, cap: root.Contains("Tracing") ? Confidence.Low : Confidence.High);

        // Entradas de desinstalação (a própria e outras com o mesmo nome)
        foreach (var root in new[]
                 {
                     HKLM + @"\SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall", HKLM + @"\SOFTWARE\WOW6432Node\Microsoft\Windows\CurrentVersion\Uninstall",
                     HKCU + @"\Software\Microsoft\Windows\CurrentVersion\Uninstall", HKCU + @"\Software\WOW6432Node\Microsoft\Windows\CurrentVersion\Uninstall",
                 })
        {
            using var k = RegistryPath.Open(root);
            foreach (var child in RegistryPath.SafeSubKeyNames(k))
            {
                var full = root + "\\" + child;
                if (full.Equals(_app.RegistryKey, StringComparison.OrdinalIgnoreCase))
                {
                    Add(LeftoverKind.RegistryKey, full, Confidence.High, "Entrada do programa em Programas e Recursos");
                    continue;
                }
                if (_otherUninstallKeys.Contains(full)) continue; // outro programa instalado: nunca é resquício
                using var ck = k!.OpenSubKey(child);
                var dn = RegistryPath.ReadString(ck, "DisplayName");
                if (dn.Length > 0 && Norm(dn) == Norm(_app.Name))
                    Add(LeftoverKind.RegistryKey, full, Confidence.High, L.T("Entrada de desinstalação com o mesmo nome"));
                else
                {
                    var m = MatchName(child);
                    if (m is not null && m.Value.Conf == Confidence.High) Add(LeftoverKind.RegistryKey, full, Confidence.High, m.Value.Reason);
                }
            }
        }

        // Windows Installer: produtos registrados com o mesmo nome
        var userData = HKLM + @"\SOFTWARE\Microsoft\Windows\CurrentVersion\Installer\UserData";
        using (var ud = RegistryPath.Open(userData))
        {
            foreach (var sid in RegistryPath.SafeSubKeyNames(ud))
            {
                var productsPath = userData + "\\" + sid + "\\Products";
                using var products = RegistryPath.Open(productsPath);
                foreach (var id in RegistryPath.SafeSubKeyNames(products))
                {
                    using var ip = products!.OpenSubKey(id + "\\InstallProperties");
                    var dn = RegistryPath.ReadString(ip, "DisplayName");
                    if (dn.Length > 0 && Norm(dn) == Norm(_app.Name))
                        Add(LeftoverKind.RegistryKey, productsPath + "\\" + id, Confidence.Medium, "Produto do Windows Installer com o mesmo nome");
                    else if (_pathHints.Count > 0 && ContainsPathHint(RegistryPath.ReadString(ip, "InstallLocation"), out _))
                        Add(LeftoverKind.RegistryKey, productsPath + "\\" + id, Confidence.Medium, "Produto do Windows Installer instalado na pasta do programa");
                }
            }
        }
        var hkcrProducts = @"HKEY_CLASSES_ROOT\Installer\Products";
        using (var products = RegistryPath.Open(hkcrProducts))
        {
            foreach (var id in RegistryPath.SafeSubKeyNames(products))
            {
                using var pk = products!.OpenSubKey(id);
                var pn = RegistryPath.ReadString(pk, "ProductName");
                if (pn.Length > 0 && Norm(pn) == Norm(_app.Name))
                    Add(LeftoverKind.RegistryKey, hkcrProducts + "\\" + id, Confidence.Medium, "Produto do Windows Installer com o mesmo nome");
            }
        }

        // Inicialização automática
        foreach (var root in new[]
                 {
                     HKCU + @"\Software\Microsoft\Windows\CurrentVersion\Run", HKCU + @"\Software\Microsoft\Windows\CurrentVersion\RunOnce",
                     HKLM + @"\SOFTWARE\Microsoft\Windows\CurrentVersion\Run", HKLM + @"\SOFTWARE\Microsoft\Windows\CurrentVersion\RunOnce",
                     HKLM + @"\SOFTWARE\WOW6432Node\Microsoft\Windows\CurrentVersion\Run", HKLM + @"\SOFTWARE\WOW6432Node\Microsoft\Windows\CurrentVersion\RunOnce",
                 })
            ScanValues(root, Confidence.High, Confidence.Medium, nameMatchCap: Confidence.Medium, label: L.T("Inicialização automática"));

        foreach (var root in new[]
                 {
                     HKCU + @"\Software\Microsoft\Windows\CurrentVersion\Explorer\StartupApproved\Run",
                     HKCU + @"\Software\Microsoft\Windows\CurrentVersion\Explorer\StartupApproved\Run32",
                     HKCU + @"\Software\Microsoft\Windows\CurrentVersion\Explorer\StartupApproved\StartupFolder",
                     HKLM + @"\SOFTWARE\Microsoft\Windows\CurrentVersion\Explorer\StartupApproved\Run",
                     HKLM + @"\SOFTWARE\Microsoft\Windows\CurrentVersion\Explorer\StartupApproved\Run32",
                 })
            ScanValues(root, Confidence.Low, Confidence.Low, nameMatchCap: Confidence.Low, label: L.T("Estado de inicialização (Gerenciador de Tarefas)"));

        // Caches do Explorer / compatibilidade (clutter)
        foreach (var root in new[]
                 {
                     HKCU + @"\Software\Classes\Local Settings\Software\Microsoft\Windows\Shell\MuiCache",
                     HKCU + @"\Software\Microsoft\Windows NT\CurrentVersion\AppCompatFlags\Compatibility Assistant\Store",
                     HKCU + @"\Software\Microsoft\Windows NT\CurrentVersion\AppCompatFlags\Layers",
                     HKLM + @"\SOFTWARE\Microsoft\Windows NT\CurrentVersion\AppCompatFlags\Layers",
                     HKCU + @"\Software\Microsoft\Windows\CurrentVersion\Explorer\FeatureUsage\AppSwitched",
                     HKCU + @"\Software\Microsoft\Windows\CurrentVersion\Explorer\FeatureUsage\ShowJumpView",
                     HKCU + @"\Software\Microsoft\Windows\CurrentVersion\Explorer\FeatureUsage\AppLaunch",
                     HKCU + @"\Software\Microsoft\Windows\CurrentVersion\Search\RecentApps",
                     HKLM + @"\SOFTWARE\Microsoft\Windows\CurrentVersion\Installer\Folders",
                 })
            ScanValues(root, Confidence.Low, Confidence.Low, nameMatchCap: null, label: L.T("Cache do Windows referente ao programa"), matchValueNames: true);

        // DLLs compartilhadas e firewall
        foreach (var root in new[] { HKLM + @"\SOFTWARE\Microsoft\Windows\CurrentVersion\SharedDLLs", HKLM + @"\SOFTWARE\WOW6432Node\Microsoft\Windows\CurrentVersion\SharedDLLs" })
            ScanValues(root, Confidence.Medium, Confidence.Medium, nameMatchCap: null, label: L.T("Contador de DLL compartilhada"), matchValueNames: true);

        ScanValues(HKLM + @"\SYSTEM\CurrentControlSet\Services\SharedAccess\Parameters\FirewallPolicy\FirewallRules",
            Confidence.Medium, Confidence.Medium, nameMatchCap: null, label: L.T("Regra do Firewall do Windows"));

        ScanValues(HKLM + @"\SOFTWARE\Microsoft\Windows\CurrentVersion\Shell Extensions\Approved",
            Confidence.Low, Confidence.Low, nameMatchCap: Confidence.Low, label: L.T("Extensão de shell aprovada"), matchData: true);

        // Store: container de dados
        if (_app.Kind == AppKind.StoreApp && _app.PackageFamilyName.Length > 0)
        {
            var storage = HKCU + @"\Software\Classes\Local Settings\Software\Microsoft\Windows\CurrentVersion\AppContainer\Storage\" + _app.PackageFamilyName.ToLowerInvariant();
            if (RegistryPath.Exists(storage)) Add(LeftoverKind.RegistryKey, storage, Confidence.High, L.T("Armazenamento do contêiner do app da Store"));
        }
    }

    private void ScanRegistryChildren(string root, bool allowWeak, Confidence cap, bool checkShellCommands = false)
    {
        using var k = RegistryPath.Open(root);
        if (k is null) return;
        foreach (var child in RegistryPath.SafeSubKeyNames(k))
        {
            _ct.ThrowIfCancellationRequested();
            if (ProtectedNames.Contains(child) && !_strong.Contains(Norm(child))) continue;
            var full = root + "\\" + child;
            var m = MatchName(child);
            if (m is not null)
            {
                Add(LeftoverKind.RegistryKey, full, Cap(m.Value.Conf, cap), m.Value.Reason);
                continue;
            }

            // ProgIDs / protocolos (Classes\foo) cujo comando de abertura ou ícone aponta para o programa
            if (checkShellCommands && !child.StartsWith('.') && !child.StartsWith('{') && (_pathHints.Count > 0 || _exeNames.Count > 0))
            {
                var hit = false;
                foreach (var sub in new[] { @"shell\open\command", "DefaultIcon" })
                {
                    using var ck = k.OpenSubKey(child + "\\" + sub);
                    if (ck is null) continue;
                    var cmd = RegistryPath.ReadString(ck, "");
                    if (cmd.Length == 0) continue;
                    if (ContainsPathHint(cmd, out var hint)) { Add(LeftoverKind.RegistryKey, full, Cap(Confidence.High, cap), "Classe/protocolo abre com um programa em " + hint); hit = true; }
                    else if (ContainsExeName(cmd, out var exe)) { Add(LeftoverKind.RegistryKey, full, Cap(Confidence.Medium, cap), "Classe/protocolo abre com " + exe); hit = true; }
                    if (hit) break;
                }
                if (hit) continue;
            }
            if (!allowWeak || !IsWeakName(child)) continue;

            using var pub = k.OpenSubKey(child);
            var subs = RegistryPath.SafeSubKeyNames(pub);
            var matched = 0;
            foreach (var sub in subs)
            {
                var mm = MatchName(sub);
                if (mm is null) continue;
                matched++;
                Add(LeftoverKind.RegistryKey, full + "\\" + sub, Cap(mm.Value.Conf, cap), mm.Value.Reason + " (dentro da chave do fabricante)");
            }
            var valueCount = RegistryPath.SafeValueNames(pub).Length;
            if (subs.Length == 0 && valueCount == 0)
                Add(LeftoverKind.RegistryKey, full, Confidence.Low, "Chave vazia com o nome do fabricante");
            else if (matched > 0 && matched == subs.Length && valueCount == 0)
                Add(LeftoverKind.RegistryKey, full, Confidence.Low, L.T("Chave do fabricante ficará vazia após a remoção"));
        }
    }

    /// <summary>Procura valores cujo conteúdo (ou nome) referencia a pasta/executável do programa.</summary>
    private void ScanValues(string keyPath, Confidence pathConf, Confidence exeConf, Confidence? nameMatchCap, string label,
        bool matchValueNames = false, bool matchData = false)
    {
        using var k = RegistryPath.Open(keyPath);
        if (k is null) return;
        foreach (var name in RegistryPath.SafeValueNames(k))
        {
            _ct.ThrowIfCancellationRequested();
            var data = RegistryPath.ValueAsSearchableText(k, name);
            var haystack = matchValueNames ? name + "|" + data : data;

            if (_pathHints.Count > 0 && ContainsPathHint(haystack, out var hint))
                Add(LeftoverKind.RegistryValue, keyPath, pathConf, label + " aponta para " + hint, name);
            else if (ContainsExeName(haystack, out var exe))
                Add(LeftoverKind.RegistryValue, keyPath, exeConf, label + " referencia " + exe, name);
            else if (nameMatchCap is not null)
            {
                var m = MatchName(name) ?? (matchData ? MatchName(data) : null);
                // "contém a palavra" é fraco demais para valores soltos do sistema
                if (m is not null && m.Value.Conf != Confidence.Low)
                    Add(LeftoverKind.RegistryValue, keyPath, Cap(m.Value.Conf, nameMatchCap.Value), label + ": " + m.Value.Reason, name);
            }
        }
    }

    private void ScanComServers()
    {
        if (_pathHints.Count == 0) return;
        foreach (var root in new[] { HKLM + @"\SOFTWARE\Classes\CLSID", HKLM + @"\SOFTWARE\Classes\WOW6432Node\CLSID", HKCU + @"\Software\Classes\CLSID" })
        {
            using var k = RegistryPath.Open(root);
            if (k is null) continue;
            foreach (var clsid in RegistryPath.SafeSubKeyNames(k))
            {
                _ct.ThrowIfCancellationRequested();
                foreach (var server in new[] { "InprocServer32", "LocalServer32", "InprocHandler32" })
                {
                    using var sk = k.OpenSubKey(clsid + "\\" + server);
                    if (sk is null) continue;
                    var path = RegistryPath.ReadString(sk, "");
                    if (path.Length == 0) continue;
                    if (ContainsPathHint(path, out var hint))
                    {
                        Add(LeftoverKind.RegistryKey, root + "\\" + clsid, Confidence.Medium, "Registro COM (" + server + ") aponta para " + hint);
                        break;
                    }
                    if (ContainsExeName(path, out var exe))
                    {
                        Add(LeftoverKind.RegistryKey, root + "\\" + clsid, Confidence.Low, "Registro COM (" + server + ") referencia " + exe);
                        break;
                    }
                }
            }
        }

        // TypeLib que aponta para a pasta
        using var tl = RegistryPath.Open(HKLM + @"\SOFTWARE\Classes\TypeLib");
        if (tl is null) return;
        foreach (var lib in RegistryPath.SafeSubKeyNames(tl))
        {
            _ct.ThrowIfCancellationRequested();
            using var lk = tl.OpenSubKey(lib);
            foreach (var ver in RegistryPath.SafeSubKeyNames(lk))
            {
                using var vk = lk!.OpenSubKey(ver);
                foreach (var lcid in RegistryPath.SafeSubKeyNames(vk))
                {
                    foreach (var arch in new[] { "win32", "win64" })
                    {
                        using var ak = vk!.OpenSubKey(lcid + "\\" + arch);
                        var path = RegistryPath.ReadString(ak, "");
                        if (path.Length > 0 && ContainsPathHint(path, out var hint))
                            Add(LeftoverKind.RegistryKey, HKLM + @"\SOFTWARE\Classes\TypeLib\" + lib, Confidence.Medium, "Biblioteca de tipos aponta para " + hint);
                    }
                }
            }
        }
    }

    private void ScanServices()
    {
        const string root = HKLM + @"\SYSTEM\CurrentControlSet\Services";
        using var k = RegistryPath.Open(root);
        if (k is null) return;
        foreach (var svc in RegistryPath.SafeSubKeyNames(k))
        {
            _ct.ThrowIfCancellationRequested();
            using var sk = k.OpenSubKey(svc);
            if (sk is null) continue;
            var image = RegistryPath.ReadString(sk, "ImagePath");
            var display = RegistryPath.ReadString(sk, "DisplayName");
            var type = sk.GetValue("Type") as int? ?? 0;
            var isDriverOrService = type is 1 or 2 or 16 or 32 or 0x50 or 0x60 or 0x110 or 0x120;
            if (!isDriverOrService) continue;

            if (image.Length > 0 && ContainsPathHint(image, out var hint))
                Add(LeftoverKind.Service, svc, Confidence.High, L.T("Serviço/driver executa a partir de ") + hint + (display.Length > 0 ? " (" + display + ")" : ""));
            else if (image.Length > 0 && ContainsExeName(image, out var exe) && !image.Contains(WindowsDir, StringComparison.OrdinalIgnoreCase))
                Add(LeftoverKind.Service, svc, Confidence.Medium, L.T("Serviço executa ") + exe + (display.Length > 0 ? " (" + display + ")" : ""));
            else
            {
                var m = MatchName(display.Length > 0 ? display : svc) ?? MatchName(svc);
                if (m is not null && m.Value.Conf != Confidence.Low && !image.Contains("svchost", StringComparison.OrdinalIgnoreCase) && !PointsToOtherProgram(image))
                    Add(LeftoverKind.Service, svc, Confidence.Medium, L.T("Serviço com nome do programa") + (display.Length > 0 ? " (" + display + ")" : ""));
            }
        }
    }

    private void ScanScheduledTasks()
    {
        ScanScheduledTasksViaSchtasks();

        var tasksRoot = Path.Combine(WindowsDir, "System32", "Tasks");
        if (!Directory.Exists(tasksRoot)) return;
        IEnumerable<string> files;
        try { files = Directory.EnumerateFiles(tasksRoot, "*", new EnumerationOptions { RecurseSubdirectories = true, IgnoreInaccessible = true }); } catch { return; }

        foreach (var file in files)
        {
            _ct.ThrowIfCancellationRequested();
            var rel = file[tasksRoot.Length..];
            if (!rel.StartsWith('\\')) rel = "\\" + rel;
            string content;
            try { content = File.ReadAllText(file); } catch { continue; }

            if (_pathHints.Count > 0 && ContainsPathHint(content, out var hint))
                Add(LeftoverKind.ScheduledTask, rel, Confidence.High, L.T("Tarefa executa algo em ") + hint);
            else if (ContainsExeName(content, out var exe))
                Add(LeftoverKind.ScheduledTask, rel, Confidence.Medium, L.T("Tarefa executa ") + exe);
            else
            {
                var m = MatchName(Path.GetFileName(file));
                if (m is not null && m.Value.Conf != Confidence.Low && !rel.StartsWith(@"\Microsoft\", StringComparison.OrdinalIgnoreCase) && !PointsToOtherProgram(content))
                    Add(LeftoverKind.ScheduledTask, rel, Confidence.Medium, L.T("Tarefa com o nome do programa"));
            }
        }
    }

    /// <summary>Lista tarefas via schtasks (funciona mesmo sem permissão de leitura em System32\Tasks).</summary>
    private void ScanScheduledTasksViaSchtasks()
    {
        var (code, output) = ProcessUtil.Run("schtasks.exe", "/Query /V /FO CSV", 60000);
        if (code != 0 || output.Length == 0) return;
        string? header = null;
        foreach (var line in output.Split('\n'))
        {
            var row = line.TrimEnd('\r');
            if (row.Length == 0) continue;
            if (header is null) { header = row; continue; }
            if (row == header) continue;
            var fields = ParseCsvLine(row);
            if (fields.Count < 9) continue;
            var taskName = fields[1];                 // "\Pasta\Nome"
            var taskToRun = fields[8];                // comando
            if (taskName.Length == 0) continue;

            if (_pathHints.Count > 0 && ContainsPathHint(taskToRun, out var hint))
                Add(LeftoverKind.ScheduledTask, taskName, Confidence.High, L.T("Tarefa executa algo em ") + hint);
            else if (ContainsExeName(taskToRun, out var exe))
                Add(LeftoverKind.ScheduledTask, taskName, Confidence.Medium, L.T("Tarefa executa ") + exe);
            else
            {
                var leaf = taskName[(taskName.LastIndexOf('\\') + 1)..];
                var m = MatchName(leaf);
                if (m is not null && m.Value.Conf != Confidence.Low && !taskName.StartsWith(@"\Microsoft\", StringComparison.OrdinalIgnoreCase) && !PointsToOtherProgram(taskToRun))
                    Add(LeftoverKind.ScheduledTask, taskName, Confidence.Medium, L.T("Tarefa com o nome do programa"));
            }
        }
    }

    private static List<string> ParseCsvLine(string line)
    {
        var fields = new List<string>();
        var sb = new StringBuilder();
        var inQuotes = false;
        for (var i = 0; i < line.Length; i++)
        {
            var c = line[i];
            if (inQuotes)
            {
                if (c == '"')
                {
                    if (i + 1 < line.Length && line[i + 1] == '"') { sb.Append('"'); i++; }
                    else inQuotes = false;
                }
                else sb.Append(c);
            }
            else if (c == '"') inQuotes = true;
            else if (c == ',') { fields.Add(sb.ToString()); sb.Clear(); }
            else sb.Append(c);
        }
        fields.Add(sb.ToString());
        return fields;
    }

    private void ScanPathVariable()
    {
        if (_pathHints.Count == 0) return;
        foreach (var key in new[] { HKCU + @"\Environment", HKLM + @"\SYSTEM\CurrentControlSet\Control\Session Manager\Environment" })
        {
            using var k = RegistryPath.Open(key);
            var raw = RegistryPath.ReadString(k, "Path");
            foreach (var seg in raw.Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
            {
                var expanded = NormalizePath(seg);
                if (expanded.Length == 0) continue;
                foreach (var hint in _pathHints)
                    if (expanded.Equals(hint, StringComparison.OrdinalIgnoreCase) || expanded.StartsWith(hint + "\\", StringComparison.OrdinalIgnoreCase))
                    {
                        Add(LeftoverKind.PathEntry, seg, Confidence.Medium, L.T("Entrada do PATH aponta para a pasta do programa"), key);
                        break;
                    }
            }
        }
    }

    // ------------------------------------------------------------------------------------------------ finalize

    private void ComputeSizes()
    {
        foreach (var item in _items.Values)
        {
            _ct.ThrowIfCancellationRequested();
            try
            {
                if (item.Kind == LeftoverKind.Folder) item.SizeBytes = DirectorySize(item.Path);
                else if (item.Kind is LeftoverKind.File or LeftoverKind.Shortcut && File.Exists(item.Path)) item.SizeBytes = new FileInfo(item.Path).Length;
            }
            catch { }
        }
    }

    private long DirectorySize(string dir)
    {
        long total = 0;
        var count = 0;
        var stack = new Stack<string>();
        stack.Push(dir);
        while (stack.Count > 0)
        {
            var d = stack.Pop();
            foreach (var f in SafeFiles(d))
            {
                try { total += new FileInfo(f).Length; } catch { }
                if (++count > 60000) return total;
            }
            foreach (var s in SafeDirs(d)) stack.Push(s);
            if ((count & 1023) == 0) _ct.ThrowIfCancellationRequested();
        }
        return total;
    }

    private List<LeftoverItem> Finalize()
    {
        var all = _items.Values.ToList();

        // remove itens aninhados dentro de outra pasta/chave já listada
        var folders = all.Where(i => i.Kind == LeftoverKind.Folder).Select(i => (Path: i.Path.TrimEnd('\\') + "\\", Conf: i.Confidence)).ToList();
        var regKeys = all.Where(i => i.Kind == LeftoverKind.RegistryKey).Select(i => (Path: i.Path.TrimEnd('\\') + "\\", Conf: i.Confidence)).ToList();

        // Um item só é descartado se estiver dentro de outro com confiança igual ou maior (um pai "Baixa" não engole um filho "Alta").
        bool Nested(LeftoverItem i)
        {
            if (i.Kind is LeftoverKind.Folder or LeftoverKind.File or LeftoverKind.Shortcut)
                return folders.Any(f => i.Path.Length > f.Path.Length && i.Path.StartsWith(f.Path, StringComparison.OrdinalIgnoreCase) && f.Conf <= i.Confidence);
            if (i.Kind is LeftoverKind.RegistryKey)
                return regKeys.Any(r => i.Path.Length > r.Path.Length && i.Path.StartsWith(r.Path, StringComparison.OrdinalIgnoreCase) && r.Conf <= i.Confidence);
            if (i.Kind is LeftoverKind.RegistryValue)
                return regKeys.Any(r => (i.Path + "\\").StartsWith(r.Path, StringComparison.OrdinalIgnoreCase) && r.Conf <= i.Confidence);
            return false;
        }

        // itens que o usuário pediu para nunca sugerir (Configurações > Exceções)
        var result = all.Where(i => !Nested(i) && !ExclusionService.IsExcluded(i.Path)).ToList();
        foreach (var i in result) i.IsSelected = i.Confidence != Confidence.Low;

        return result
            .OrderBy(i => i.Confidence)
            .ThenBy(i => i.Kind)
            .ThenBy(i => i.Path, StringComparer.OrdinalIgnoreCase)
            .ToList();
    }
}

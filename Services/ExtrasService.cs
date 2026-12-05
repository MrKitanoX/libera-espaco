using System.Diagnostics;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using LiberaEspaco.Infrastructure;
using Microsoft.Win32;

namespace LiberaEspaco.Services;

// ==================================================================================================== menu de contexto

public sealed class ContextMenuItem : ObservableObject
{
    public string Name { get; init; } = "";
    /// <summary>verb (comando simples) ou shellex (extensão do shell, DLL).</summary>
    public string Type { get; init; } = "";
    public string Locations { get; set; } = "";
    public string Command { get; init; } = "";
    public string FilePath { get; init; } = "";
    public string Publisher { get; init; } = "";
    public bool IsMicrosoft { get; init; }
    /// <summary>Chaves do verbo (uma por local), ou o CLSID da extensão.</summary>
    public List<string> Keys { get; } = [];
    public string Clsid { get; init; } = "";
    public bool RequiresAdmin { get; set; }

    private bool _isEnabled;
    public bool IsEnabled { get => _isEnabled; set { if (Set(ref _isEnabled, value)) OnPropertyChanged(nameof(StateText)); } }

    private string _status = "";
    public string Status { get => _status; set => Set(ref _status, value); }

    private bool _failed;
    public bool Failed { get => _failed; set => Set(ref _failed, value); }

    public bool CanToggle => !RequiresAdmin || ViewModels.MainViewModel.IsElevated;
    public void Resync() => OnPropertyChanged(nameof(IsEnabled));
    public string StateText => IsEnabled ? L.T("Ativo") : L.T("Oculto");
    public string TypeText => Type == "verb" ? L.T("Comando") : L.T("Extensão do shell");
    public string PublisherText => Publisher.Length > 0 ? Publisher : L.T("Fabricante desconhecido");
    public string SearchBlob => (Name + " " + Publisher + " " + Command + " " + FilePath + " " + Locations).ToLowerInvariant();
}

public static class ContextMenuService
{
    private const string BlockedKey = @"HKEY_LOCAL_MACHINE\SOFTWARE\Microsoft\Windows\CurrentVersion\Shell Extensions\Blocked";

    private static readonly (string Sub, string Label)[] Locations =
    [
        ("*", "Arquivos"),
        ("AllFilesystemObjects", "Arquivos e pastas"),
        ("Directory", "Pastas"),
        ("Directory\\Background", "Fundo da pasta"),
        ("Folder", "Pastas"),
        ("Drive", "Unidades"),
        ("DesktopBackground", L.T("Área de trabalho")),
    ];

    private static readonly string[] Hives = [@"HKEY_CURRENT_USER\Software\Classes", @"HKEY_LOCAL_MACHINE\SOFTWARE\Classes"];

    [System.Runtime.InteropServices.DllImport("shlwapi.dll", CharSet = System.Runtime.InteropServices.CharSet.Unicode)]
    private static extern int SHLoadIndirectString(string src, StringBuilder outBuf, int cch, IntPtr reserved);

    private static string Resolve(string s)
    {
        if (!s.StartsWith('@')) return s;
        var sb = new StringBuilder(512);
        if (SHLoadIndirectString(s, sb, sb.Capacity, IntPtr.Zero) == 0 && sb.Length > 0) return sb.ToString();
        var semi = s.LastIndexOf(';');
        return semi > 0 && semi < s.Length - 1 ? s[(semi + 1)..] : s;
    }

    private static string CleanLabel(string s) => Regex.Replace(Resolve(s), "&(?!&)", "").Replace("&&", "&").Trim();

    private static string Company(string file)
    {
        try { return File.Exists(file) ? FileVersionInfo.GetVersionInfo(file).CompanyName?.Trim() ?? "" : ""; }
        catch { return ""; }
    }

    public static Task<List<ContextMenuItem>> LoadAsync() => Task.Run(Load);

    public static List<ContextMenuItem> Load()
    {
        var verbs = new Dictionary<string, ContextMenuItem>(StringComparer.OrdinalIgnoreCase);
        var handlers = new Dictionary<string, ContextMenuItem>(StringComparer.OrdinalIgnoreCase);
        var blocked = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        using (var b = RegistryPath.Open(BlockedKey)) foreach (var v in RegistryPath.SafeValueNames(b)) blocked.Add(v);
        using (var b = RegistryPath.Open(@"HKEY_CURRENT_USER\Software\Microsoft\Windows\CurrentVersion\Shell Extensions\Blocked")) foreach (var v in RegistryPath.SafeValueNames(b)) blocked.Add(v);

        foreach (var hive in Hives)
        {
            var machine = hive.StartsWith("HKEY_LOCAL_MACHINE");
            foreach (var (sub, ptLabel) in Locations)
            {
                var label = L.T(ptLabel);
                // ---- verbos estáticos: shell\<verbo>
                var shellPath = hive + "\\" + sub + "\\shell";
                using (var shell = RegistryPath.Open(shellPath))
                {
                    foreach (var verb in RegistryPath.SafeSubKeyNames(shell))
                    {
                        using var vk = shell!.OpenSubKey(verb);
                        if (vk is null) continue;
                        var mui = RegistryPath.ReadString(vk, "MUIVerb");
                        var def = RegistryPath.ReadString(vk, "");
                        var name = CleanLabel(mui.Length > 0 ? mui : def.Length > 0 ? def : verb);
                        string cmd, delegateClsid;
                        using (var ck = vk.OpenSubKey("command"))
                        {
                            cmd = RegistryPath.ReadString(ck, "");
                            delegateClsid = RegistryPath.ReadString(ck, "DelegateExecute");
                        }
                        string exe = "", company = "";
                        var handler = RegistryPath.ReadString(vk, "ExplorerCommandHandler");
                        if (handler.Length == 0) handler = delegateClsid;
                        if (cmd.Length == 0 && handler.Length > 0)
                        {
                            // implementado por um componente COM: o fabricante é o da DLL
                            var (_, dll) = ClsidInfo(handler);
                            cmd = dll.Length > 0 ? dll : L.T("(componente COM ") + handler + ")";
                            exe = dll;
                            company = Company(dll);
                        }
                        else if (cmd.Length == 0 && (RegistryPath.ReadString(vk, "SubCommands").Length > 0 || RegistryPath.SafeSubKeyNames(vk.OpenSubKey("shell")).Length > 0))
                        {
                            // submenu: o primeiro subcomando com linha de comando revela o programa
                            using var subShell = vk.OpenSubKey("shell");
                            var first = RegistryPath.SafeSubKeyNames(subShell)
                                .Select(n => { using var sc = subShell!.OpenSubKey(n + "\\command"); return RegistryPath.ReadString(sc, ""); })
                                .FirstOrDefault(c => c.Length > 0) ?? "";
                            cmd = first.Length > 0 ? L.T("(submenu) ") + first : "(submenu)";
                            if (first.Length > 0) (exe, company, _) = StartupService.Inspect(first);
                        }
                        else if (cmd.Length > 0) (exe, company, _) = StartupService.Inspect(cmd);
                        // verbo sem comando, sem COM e sem submenu: é um verbo embutido do Explorer
                        var builtIn = exe.Length == 0 && company.Length == 0 && !cmd.StartsWith("(submenu)", StringComparison.Ordinal) && machine;
                        var keyPath = shellPath + "\\" + verb;
                        var dedupe = name + "|" + cmd;
                        if (!verbs.TryGetValue(dedupe, out var item))
                        {
                            item = new ContextMenuItem
                            {
                                Name = name, Type = "verb", Command = cmd, FilePath = exe, Publisher = company,
                                IsMicrosoft = builtIn || company.Contains("Microsoft", StringComparison.OrdinalIgnoreCase),
                                IsEnabled = vk.GetValue("LegacyDisable") is null && vk.GetValue("ProgrammaticAccessOnly") is null,
                                RequiresAdmin = machine
                            };
                            verbs[dedupe] = item;
                        }
                        if (!item.Keys.Contains(keyPath)) item.Keys.Add(keyPath);
                        if (machine) item.RequiresAdmin = true;
                        if (!item.Locations.Contains(label)) item.Locations = item.Locations.Length == 0 ? label : item.Locations + ", " + label;
                    }
                }

                // ---- extensões do shell: shellex\ContextMenuHandlers\<nome> = {CLSID}
                var hPath = hive + "\\" + sub + "\\shellex\\ContextMenuHandlers";
                using var hk = RegistryPath.Open(hPath);
                foreach (var hname in RegistryPath.SafeSubKeyNames(hk))
                {
                    using var ek = hk!.OpenSubKey(hname);
                    var clsid = RegistryPath.ReadString(ek, "").Trim();
                    if (!Regex.IsMatch(clsid, @"^\{[0-9A-Fa-f\-]{36}\}$"))
                    {
                        if (Regex.IsMatch(hname, @"^\{[0-9A-Fa-f\-]{36}\}$")) clsid = hname; else continue;
                    }
                    if (!handlers.TryGetValue(clsid, out var item))
                    {
                        var (clsName, dll) = ClsidInfo(clsid);
                        var company = Company(dll);
                        var display = hname.StartsWith('{') ? (clsName.Length > 0 ? clsName : hname) : hname;
                        item = new ContextMenuItem
                        {
                            Name = display.TrimStart(' ', '-', '_'), Type = "shellex", Clsid = clsid, FilePath = dll, Command = dll, Publisher = company,
                            IsMicrosoft = company.Contains("Microsoft", StringComparison.OrdinalIgnoreCase) || dll.Contains(@"\Windows\System32\", StringComparison.OrdinalIgnoreCase),
                            IsEnabled = !blocked.Contains(clsid),
                            RequiresAdmin = true
                        };
                        handlers[clsid] = item;
                    }
                    if (!item.Locations.Contains(label)) item.Locations = item.Locations.Length == 0 ? label : item.Locations + ", " + label;
                }
            }
        }
        return verbs.Values.Concat(handlers.Values).OrderBy(i => i.IsMicrosoft).ThenBy(i => i.Name, StringComparer.CurrentCultureIgnoreCase).ToList();
    }

    private static (string Name, string Dll) ClsidInfo(string clsid)
    {
        foreach (var root in new[] { @"HKEY_CURRENT_USER\Software\Classes\CLSID\", @"HKEY_LOCAL_MACHINE\SOFTWARE\Classes\CLSID\", @"HKEY_LOCAL_MACHINE\SOFTWARE\Classes\WOW6432Node\CLSID\" })
        {
            using var k = RegistryPath.Open(root + clsid);
            if (k is null) continue;
            var name = RegistryPath.ReadString(k, "");
            string dll;
            using (var ip = k.OpenSubKey("InprocServer32")) dll = Environment.ExpandEnvironmentVariables(RegistryPath.ReadString(ip, "").Trim('"'));
            return (name, dll);
        }
        return ("", "");
    }

    /// <summary>Oculta ou mostra o item. Verbos: valor LegacyDisable. Extensões: lista Blocked do Windows.</summary>
    public static string? SetEnabled(ContextMenuItem item, bool enabled)
    {
        try
        {
            if (item.Type == "verb")
            {
                foreach (var key in item.Keys)
                {
                    using var k = RegistryPath.Open(key, writable: true);
                    if (k is null) return L.T("chave não encontrada: ") + key;
                    if (enabled) k.DeleteValue("LegacyDisable", false);
                    else k.SetValue("LegacyDisable", "", RegistryValueKind.String);
                }
                return null;
            }
            using var b = RegistryPath.Open(BlockedKey, writable: true) ?? Registry.LocalMachine.CreateSubKey(@"SOFTWARE\Microsoft\Windows\CurrentVersion\Shell Extensions\Blocked", true);
            if (b is null) return L.T("não foi possível abrir a lista Blocked");
            if (enabled) b.DeleteValue(item.Clsid, false);
            else b.SetValue(item.Clsid, item.Name, RegistryValueKind.String);
            using var hb = RegistryPath.Open(@"HKEY_CURRENT_USER\Software\Microsoft\Windows\CurrentVersion\Shell Extensions\Blocked", writable: true);
            if (enabled) hb?.DeleteValue(item.Clsid, false);
            return null;
        }
        catch (UnauthorizedAccessException) { return L.T("acesso negado (execute como administrador)"); }
        catch (System.Security.SecurityException) { return L.T("acesso negado (execute como administrador)"); }
        catch (Exception ex) { return ex.Message; }
    }

    public static void RestartExplorer()
    {
        foreach (var p in Process.GetProcessesByName("explorer")) { try { p.Kill(); p.WaitForExit(5000); } catch { } finally { p.Dispose(); } }
        Thread.Sleep(800);
        if (Process.GetProcessesByName("explorer").Length == 0)
            Process.Start(new ProcessStartInfo(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "explorer.exe")) { UseShellExecute = true });
    }
}

// ==================================================================================================== extensões de navegador

public sealed class BrowserExtension : ObservableObject
{
    public string Browser { get; init; } = "";
    public string Profile { get; init; } = "";
    public string ProfileDir { get; init; } = "";
    public string Id { get; init; } = "";
    public string Name { get; init; } = "";
    public string Version { get; init; } = "";
    public string Description { get; init; } = "";
    public bool IsEnabled { get; init; }
    public bool FromStore { get; init; }
    public string InstallSource { get; init; } = "";
    public List<string> RiskyPermissions { get; init; } = [];
    public string BrowserExe { get; init; } = "";
    public string ManagerUrl { get; init; } = "";

    public bool InstalledTwice { get; set; }
    public string StateText => IsEnabled ? L.T("Ativa") : L.T("Desativada");
    public string RiskText => RiskyPermissions.Count == 0 ? "" : string.Join(" • ", RiskyPermissions);
    public bool HasRisk => RiskyPermissions.Count > 0;
    public string Where => Browser + (Profile.Length > 0 ? " • " + Profile : "");
    public string SearchBlob => (Name + " " + Browser + " " + Id + " " + Description).ToLowerInvariant();
}

public static class BrowserExtensionsService
{
    private static readonly string LocalAppData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
    private static readonly string RoamingAppData = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);

    private static readonly Dictionary<string, string> RiskLabels = new(StringComparer.OrdinalIgnoreCase)
    {
        ["<all_urls>"] = L.T("lê e altera todos os sites"),
        ["*://*/*"] = L.T("lê e altera todos os sites"),
        ["http://*/*"] = L.T("lê e altera todos os sites"),
        ["https://*/*"] = L.T("lê e altera todos os sites"),
        ["webRequest"] = L.T("intercepta o tráfego"),
        ["webRequestBlocking"] = L.T("intercepta o tráfego"),
        ["declarativeNetRequest"] = L.T("bloqueia ou redireciona requisições"),
        ["proxy"] = "controla o proxy",
        ["debugger"] = L.T("acesso de depuração"),
        ["nativeMessaging"] = "conversa com programas do PC",
        ["management"] = L.T("gerencia outras extensões"),
        ["cookies"] = "acessa cookies",
        ["history"] = L.T("lê o histórico"),
        ["clipboardRead"] = L.T("lê a área de transferência"),
        ["downloads"] = "gerencia downloads",
        ["privacy"] = L.T("altera configurações de privacidade"),
    };

    public static Task<List<BrowserExtension>> LoadAsync() => Task.Run(Load);

    public static List<BrowserExtension> Load()
    {
        var list = new List<BrowserExtension>();
        var chromium = new (string Root, string Name, string Exe, string Scheme)[]
        {
            (Path.Combine(LocalAppData, "Google", "Chrome", "User Data"), "Chrome", "chrome.exe", "chrome"),
            (Path.Combine(LocalAppData, "Microsoft", "Edge", "User Data"), "Edge", "msedge.exe", "edge"),
            (Path.Combine(LocalAppData, "BraveSoftware", "Brave-Browser", "User Data"), "Brave", "brave.exe", "brave"),
            (Path.Combine(LocalAppData, "Vivaldi", "User Data"), "Vivaldi", "vivaldi.exe", "vivaldi"),
            (Path.Combine(RoamingAppData, "Opera Software", "Opera Stable"), "Opera", "opera.exe", "opera"),
            (Path.Combine(RoamingAppData, "Opera Software", "Opera GX Stable"), "Opera GX", "opera.exe", "opera"),
        };
        foreach (var (root, browser, exe, scheme) in chromium)
        {
            if (!Directory.Exists(root)) continue;
            var profiles = new List<string>();
            try { profiles.AddRange(Directory.EnumerateDirectories(root).Where(d => File.Exists(Path.Combine(d, "Preferences")))); } catch { }
            if (profiles.Count == 0 && File.Exists(Path.Combine(root, "Preferences"))) profiles.Add(root);
            var localState = ReadJson(Path.Combine(root, "Local State"));
            foreach (var p in profiles)
            {
                try { list.AddRange(ReadChromiumProfile(browser, p, exe, scheme, localState)); }
                catch (Exception ex) { Log.Warn("Extensões de " + browser + " (" + p + "): " + ex.Message); }
            }
        }
        try { list.AddRange(ReadFirefox()); } catch (Exception ex) { Log.Warn("Extensões do Firefox: " + ex.Message); }
        foreach (var dup in list.GroupBy(e => e.ProfileDir + "|" + e.Name.ToLowerInvariant()).Where(g => g.Count() > 1))
            foreach (var e in dup) e.InstalledTwice = true;
        return list.OrderByDescending(e => e.HasRisk && !e.FromStore).ThenBy(e => e.Browser).ThenBy(e => e.Name, StringComparer.CurrentCultureIgnoreCase).ToList();
    }

    private static JsonElement? ReadJson(string file)
    {
        try
        {
            if (!File.Exists(file)) return null;
            using var fs = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            using var doc = JsonDocument.Parse(fs, new JsonDocumentOptions { AllowTrailingCommas = true, CommentHandling = JsonCommentHandling.Skip });
            return doc.RootElement.Clone();
        }
        catch { return null; }
    }

    private static JsonElement? Path_(JsonElement? e, params string[] path)
    {
        var cur = e;
        foreach (var p in path)
        {
            if (cur is not { ValueKind: JsonValueKind.Object } o || !o.TryGetProperty(p, out var next)) return null;
            cur = next;
        }
        return cur;
    }

    private static IEnumerable<BrowserExtension> ReadChromiumProfile(string browser, string profileDir, string exe, string scheme, JsonElement? localState)
    {
        var profileName = Path.GetFileName(profileDir);
        var display = Path_(localState, "profile", "info_cache", profileName, "name") is { ValueKind: JsonValueKind.String } n ? n.GetString() ?? profileName : profileName;
        var prefs = ReadJson(Path.Combine(profileDir, "Preferences"));
        var secure = ReadJson(Path.Combine(profileDir, "Secure Preferences"));
        var settingsA = Path_(prefs, "extensions", "settings");
        var settingsB = Path_(secure, "extensions", "settings");

        var extDir = Path.Combine(profileDir, "Extensions");
        if (!Directory.Exists(extDir)) yield break;
        foreach (var idDir in Directory.EnumerateDirectories(extDir))
        {
            var id = Path.GetFileName(idDir);
            if (id.Equals("Temp", StringComparison.OrdinalIgnoreCase)) continue;
            var verDir = Directory.EnumerateDirectories(idDir).OrderByDescending(d => d, StringComparer.Ordinal).FirstOrDefault();
            if (verDir is null) continue;
            var manifest = ReadJson(Path.Combine(verDir, "manifest.json"));
            if (manifest is null) continue;

            JsonElement? setting = null;
            foreach (var s in new[] { settingsB, settingsA })
                if (s is { ValueKind: JsonValueKind.Object } so && so.TryGetProperty(id, out var v)) { setting = v; break; }
            var location = setting is { } st && st.TryGetProperty("location", out var loc) && loc.TryGetInt32(out var li) ? li : 1;
            if (location is 5 or 10) continue; // extensões internas do navegador
            var enabled = true;
            if (setting is { } st2)
            {
                if (st2.TryGetProperty("state", out var state) && state.TryGetInt32(out var si) && si == 0) enabled = false;
                if (st2.TryGetProperty("disable_reasons", out var dr) && ((dr.ValueKind == JsonValueKind.Array && dr.GetArrayLength() > 0) || (dr.ValueKind == JsonValueKind.Number && dr.GetInt32() != 0))) enabled = false;
            }

            var m = manifest.Value;
            var name = Localize(Str(m, "name"), verDir, m);
            if (name.Length == 0) name = id;
            var updateUrl = Str(m, "update_url");
            var fromStore = updateUrl.Contains("clients2.google.com", StringComparison.OrdinalIgnoreCase) || updateUrl.Contains("edge.microsoft.com", StringComparison.OrdinalIgnoreCase)
                            || updateUrl.Contains("extension-updates.opera.com", StringComparison.OrdinalIgnoreCase);
            var source = location switch
            {
                4 => L.T("Instalada manualmente (descompactada)"),
                3 or 2 or 6 => L.T("Instalada por um programa do PC"),
                7 or 9 => L.T("Instalada por política"),
                8 => L.T("Carregada pela linha de comando"),
                _ => updateUrl.Contains("clients2.google.com", StringComparison.OrdinalIgnoreCase) ? "Chrome Web Store"
                    : updateUrl.Contains("edge.microsoft.com", StringComparison.OrdinalIgnoreCase) ? "Loja do Edge"
                    : updateUrl.Contains("opera.com", StringComparison.OrdinalIgnoreCase) ? "Loja do Opera"
                    : L.T("Fora da loja")
            };
            var perms = new List<string>();
            foreach (var key in new[] { "permissions", "host_permissions", "optional_permissions" })
                if (m.TryGetProperty(key, out var arr) && arr.ValueKind == JsonValueKind.Array)
                    foreach (var p in arr.EnumerateArray())
                        if (p.ValueKind == JsonValueKind.String && RiskLabels.TryGetValue(p.GetString() ?? "", out var riskLabel) && L.T(riskLabel) is var label && !perms.Contains(label) && key != "optional_permissions")
                            perms.Add(label);
            if (m.TryGetProperty("content_scripts", out var cs) && cs.ValueKind == JsonValueKind.Array)
                foreach (var c in cs.EnumerateArray())
                    if (c.TryGetProperty("matches", out var mt) && mt.ValueKind == JsonValueKind.Array && mt.EnumerateArray().Any(x => x.GetString() is "<all_urls>" or "*://*/*" or "http://*/*" or "https://*/*")
                        && !perms.Contains(L.T("lê e altera todos os sites")))
                        perms.Add(L.T("lê e altera todos os sites"));

            yield return new BrowserExtension
            {
                Browser = browser, Profile = display, ProfileDir = profileDir, Id = id, Name = name, Version = Str(m, "version"),
                Description = Localize(Str(m, "description"), verDir, m), IsEnabled = enabled, FromStore = fromStore && location is 1 or 0, InstallSource = source,
                RiskyPermissions = perms, BrowserExe = exe, ManagerUrl = scheme + "://extensions/?id=" + id
            };
        }
    }

    private static string Str(JsonElement e, string name) => e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() ?? "" : "";

    private static string Localize(string text, string extDir, JsonElement manifest)
    {
        var m = Regex.Match(text, "^__MSG_(.+)__$");
        if (!m.Success) return text;
        var key = m.Groups[1].Value;
        var locales = new[] { "pt_BR", "pt", Str(manifest, "default_locale"), "en", "en_US" }.Where(l => l.Length > 0).Distinct();
        foreach (var loc in locales)
        {
            var msgs = ReadJson(Path.Combine(extDir, "_locales", loc, "messages.json"));
            if (msgs is not { ValueKind: JsonValueKind.Object } o) continue;
            foreach (var prop in o.EnumerateObject())
                if (prop.Name.Equals(key, StringComparison.OrdinalIgnoreCase) && prop.Value.TryGetProperty("message", out var msg))
                    return msg.GetString() ?? text;
        }
        return text;
    }

    private static IEnumerable<BrowserExtension> ReadFirefox()
    {
        var root = Path.Combine(RoamingAppData, "Mozilla", "Firefox", "Profiles");
        if (!Directory.Exists(root)) yield break;
        foreach (var p in Directory.EnumerateDirectories(root))
        {
            var json = ReadJson(Path.Combine(p, "extensions.json"));
            if (Path_(json, "addons") is not { ValueKind: JsonValueKind.Array } addons) continue;
            foreach (var a in addons.EnumerateArray())
            {
                if (Str(a, "type") != "extension") continue;
                if (a.TryGetProperty("location", out var loc) && loc.GetString() is "app-builtin" or "app-system-defaults" or "app-system-addons") continue;
                var name = Path_(a, "defaultLocale", "name") is { ValueKind: JsonValueKind.String } n ? n.GetString() ?? "" : Str(a, "id");
                var active = a.TryGetProperty("active", out var act) && act.ValueKind == JsonValueKind.True;
                var perms = new List<string>();
                if (Path_(a, "userPermissions", "permissions") is { ValueKind: JsonValueKind.Array } pa)
                    foreach (var x in pa.EnumerateArray()) if (RiskLabels.TryGetValue(x.GetString() ?? "", out var l) && !perms.Contains(l)) perms.Add(l);
                if (Path_(a, "userPermissions", "origins") is { ValueKind: JsonValueKind.Array } oa && oa.EnumerateArray().Any(x => x.GetString() is "<all_urls>" or "*://*/*"))
                    perms.Add(L.T("lê e altera todos os sites"));
                var signed = Str(a, "signedState") is var ss && ss.Length > 0 || (a.TryGetProperty("signedState", out var sv) && sv.ValueKind == JsonValueKind.Number && sv.GetInt32() > 0);
                yield return new BrowserExtension
                {
                    Browser = "Firefox", Profile = Path.GetFileName(p).Split('.').Last(), ProfileDir = p, Id = Str(a, "id"), Name = name, Version = Str(a, "version"),
                    Description = Path_(a, "defaultLocale", "description") is { ValueKind: JsonValueKind.String } d ? d.GetString() ?? "" : "",
                    IsEnabled = active, FromStore = signed, InstallSource = signed ? "addons.mozilla.org" : L.T("Fora da loja"), RiskyPermissions = perms,
                    BrowserExe = "firefox.exe", ManagerUrl = "about:addons"
                };
            }
        }
    }

    /// <summary>Abre a página de extensões do navegador no perfil certo, focada na extensão.</summary>
    public static void OpenManager(BrowserExtension e)
    {
        try
        {
            var exe = ResolveBrowserExe(e.BrowserExe);
            var args = e.Browser == "Firefox"
                ? "-new-tab about:addons"
                : "--profile-directory=\"" + Path.GetFileName(e.ProfileDir) + "\" " + e.ManagerUrl;
            Process.Start(new ProcessStartInfo(exe, args) { UseShellExecute = true });
        }
        catch (Exception ex) { Log.Error("Falha ao abrir o gerenciador de extensões", ex); }
    }

    private static string ResolveBrowserExe(string exe)
    {
        foreach (var root in new[] { @"HKEY_LOCAL_MACHINE\SOFTWARE\Microsoft\Windows\CurrentVersion\App Paths\", @"HKEY_CURRENT_USER\Software\Microsoft\Windows\CurrentVersion\App Paths\" })
        {
            using var k = RegistryPath.Open(root + exe);
            var path = RegistryPath.ReadString(k, "").Trim('"');
            if (path.Length > 0 && File.Exists(path)) return path;
        }
        return exe;
    }
}

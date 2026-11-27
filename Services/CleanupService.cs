using System.Runtime.InteropServices;
using LiberaEspaco.Infrastructure;
using LiberaEspaco.Models;

namespace LiberaEspaco.Services;

/// <summary>Um alvo de limpeza: pasta cujo conteúdo é apagado (ou arquivos por padrão).</summary>
public sealed record CleanTarget(string Path, string Pattern = "*", bool Recursive = true, double MinAgeHours = 0, bool DeleteRoot = false);

public enum CleanupKind { Files, RecycleBin, WindowsUpdate }

public sealed class CleanupCategory : ObservableObject
{
    public string Id { get; init; } = "";
    public string Name { get; init; } = "";
    public string Description { get; init; } = "";
    public string Glyph { get; init; } = "\uE74D";
    public bool DefaultSelected { get; init; } = true;
    public bool RequiresAdmin { get; init; }
    public CleanupKind Kind { get; init; } = CleanupKind.Files;
    public List<CleanTarget> Targets { get; init; } = [];

    private bool _isSelected;
    public bool IsSelected { get => _isSelected; set => Set(ref _isSelected, value); }

    private long _sizeBytes;
    public long SizeBytes { get => _sizeBytes; set { if (Set(ref _sizeBytes, value)) OnPropertyChanged(nameof(SizeText)); } }

    private int _fileCount;
    public int FileCount { get => _fileCount; set { if (Set(ref _fileCount, value)) OnPropertyChanged(nameof(SizeText)); } }

    private bool _isScanning;
    public bool IsScanning { get => _isScanning; set { if (Set(ref _isScanning, value)) OnPropertyChanged(nameof(SizeText)); } }

    private string _status = "";
    public string Status { get => _status; set => Set(ref _status, value); }

    private bool _failed;
    public bool Failed { get => _failed; set => Set(ref _failed, value); }

    public bool IsAvailable => !RequiresAdmin || ViewModels.MainViewModel.IsElevated;
    public string SizeText => IsScanning ? "analisando…" : SizeBytes == 0 && FileCount == 0 ? "vazio" : Format.Bytes(SizeBytes) + (FileCount > 0 ? " • " + FileCount + (FileCount == 1 ? " arquivo" : " arquivos") : "");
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

    public static List<CleanupCategory> BuildCategories()
    {
        var list = new List<CleanupCategory>
        {
            new()
            {
                Id = "user-temp", Name = "Arquivos temporários do usuário", Glyph = "\uE8B7",
                Description = "%TEMP% — sobras de instaladores, extrações e programas. Arquivos criados na última hora são preservados.",
                Targets = [new CleanTarget(Path.GetTempPath().TrimEnd('\\'), MinAgeHours: 1)]
            },
            new()
            {
                Id = "win-temp", Name = "Arquivos temporários do Windows", Glyph = "\uE770", RequiresAdmin = true,
                Description = @"C:\Windows\Temp — temporários do sistema e de serviços.",
                Targets = [new CleanTarget(Path.Combine(WindowsDir, "Temp"), MinAgeHours: 1)]
            },
            new()
            {
                Id = "browsers", Name = "Cache de navegadores", Glyph = "\uE774",
                Description = "Chrome, Edge, Brave, Opera, Vivaldi e Firefox. Não apaga senhas, histórico nem favoritos. Feche o navegador para limpar tudo.",
                Targets = BrowserCacheTargets()
            },
            new()
            {
                Id = "apps", Name = "Cache de aplicativos", Glyph = "\uE7FC",
                Description = "Discord, Spotify, Steam (páginas web), Teams, Slack, WhatsApp, Telegram, Epic Games. Os apps recriam o cache ao abrir.",
                Targets = AppCacheTargets()
            },
            new()
            {
                Id = "inetcache", Name = "Cache de Internet do Windows", Glyph = "\uE701",
                Description = "INetCache e WebCache usados por componentes do sistema (Explorer, Internet Explorer, apps antigos).",
                Targets =
                [
                    new CleanTarget(Path.Combine(LocalAppData, "Microsoft", "Windows", "INetCache")),
                    new CleanTarget(Path.Combine(LocalAppData, "Microsoft", "Windows", "INetCookies", "Low")),
                ]
            },
            new()
            {
                Id = "thumbs", Name = "Cache de miniaturas e ícones", Glyph = "\uEB9F",
                Description = "thumbcache_*.db e iconcache_*.db do Explorer. O Windows recria conforme você navega nas pastas.",
                Targets =
                [
                    new CleanTarget(Path.Combine(LocalAppData, "Microsoft", "Windows", "Explorer"), "thumbcache_*.db", Recursive: false),
                    new CleanTarget(Path.Combine(LocalAppData, "Microsoft", "Windows", "Explorer"), "iconcache_*.db", Recursive: false),
                ]
            },
            new()
            {
                Id = "wer", Name = "Relatórios de erro e despejos de memória", Glyph = "\uE7BA",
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
                Id = "logs", Name = "Logs antigos de instaladores", Glyph = "\uE9D9",
                Description = "Logs .log/.txt soltos em %TEMP% e logs do Windows Installer com mais de 7 dias.",
                Targets =
                [
                    new CleanTarget(Path.GetTempPath().TrimEnd('\\'), "*.log", Recursive: false, MinAgeHours: 24 * 7),
                    new CleanTarget(Path.GetTempPath().TrimEnd('\\'), "MSI*.LOG", Recursive: false, MinAgeHours: 24 * 7),
                    new CleanTarget(Path.GetTempPath().TrimEnd('\\'), "dd_*.log", Recursive: false, MinAgeHours: 24 * 7),
                ]
            },
            new()
            {
                Id = "shaders", Name = "Cache de shaders (GPU)", Glyph = "\uE7F4", DefaultSelected = false,
                Description = "DirectX, NVIDIA e AMD. Libera bastante espaço, mas os jogos vão recompilar shaders (engasgos nas primeiras partidas).",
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
                Id = "devtools", Name = "Cache de ferramentas de desenvolvimento", Glyph = "\uE943", DefaultSelected = false,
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
            new()
            {
                Id = "wu", Name = "Cache do Windows Update", Glyph = "\uE777", RequiresAdmin = true, DefaultSelected = false, Kind = CleanupKind.WindowsUpdate,
                Description = @"C:\Windows\SoftwareDistribution\Download — pacotes de atualização já instalados. O serviço Windows Update é parado e reiniciado.",
                Targets = [new CleanTarget(Path.Combine(WindowsDir, "SoftwareDistribution", "Download"))]
            },
            new()
            {
                Id = "minidump", Name = "Despejos de tela azul (Minidump)", Glyph = "\uE7BA", RequiresAdmin = true, DefaultSelected = false,
                Description = @"C:\Windows\Minidump e MEMORY.DMP — úteis só para diagnosticar travamentos antigos.",
                Targets =
                [
                    new CleanTarget(Path.Combine(WindowsDir, "Minidump")),
                    new CleanTarget(WindowsDir, "MEMORY.DMP", Recursive: false),
                ]
            },
            new()
            {
                Id = "recycle", Name = "Lixeira", Glyph = "\uE74D", DefaultSelected = false, Kind = CleanupKind.RecycleBin,
                Description = "Esvazia a Lixeira de todas as unidades. Não dá para recuperar depois.",
            },
        };
        foreach (var c in list) c.IsSelected = c.DefaultSelected && c.IsAvailable;
        return list;
    }

    private static List<CleanTarget> BrowserCacheTargets()
    {
        var targets = new List<CleanTarget>();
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
        foreach (var (root, _) in chromium)
        {
            if (!Directory.Exists(root)) continue;
            // perfis: Default, Profile 1, … (Opera usa a raiz como perfil)
            var profiles = new List<string>();
            try { profiles.AddRange(Directory.EnumerateDirectories(root).Where(d => { var n = Path.GetFileName(d); return n.Equals("Default", StringComparison.OrdinalIgnoreCase) || n.StartsWith("Profile ", StringComparison.OrdinalIgnoreCase) || n.Equals("Guest Profile", StringComparison.OrdinalIgnoreCase); })); } catch { }
            if (profiles.Count == 0) profiles.Add(root);
            foreach (var p in profiles)
                foreach (var sub in new[] { "Cache", "Code Cache", "GPUCache", "Service Worker\\CacheStorage", "Service Worker\\ScriptCache", "DawnCache", "DawnGraphiteCache", "DawnWebGPUCache", "GrShaderCache", "ShaderCache", "Media Cache" })
                    targets.Add(new CleanTarget(Path.Combine(p, sub)));
            foreach (var sub in new[] { "ShaderCache", "GrShaderCache", "GraphiteDawnCache" })
                targets.Add(new CleanTarget(Path.Combine(root, sub)));
        }

        var firefox = Path.Combine(LocalAppData, "Mozilla", "Firefox", "Profiles");
        if (Directory.Exists(firefox))
        {
            try
            {
                foreach (var p in Directory.EnumerateDirectories(firefox))
                {
                    targets.Add(new CleanTarget(Path.Combine(p, "cache2")));
                    targets.Add(new CleanTarget(Path.Combine(p, "startupCache")));
                    targets.Add(new CleanTarget(Path.Combine(p, "shader-cache")));
                    targets.Add(new CleanTarget(Path.Combine(p, "thumbnails")));
                }
            }
            catch { }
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
                if (c.Kind == CleanupKind.RecycleBin)
                {
                    (bytes, count) = RecycleBinInfo();
                }
                else
                {
                    foreach (var t in c.Targets)
                        foreach (var f in EnumerateTargetFiles(t))
                        {
                            ct.ThrowIfCancellationRequested();
                            try { bytes += f.Length; count++; } catch { }
                        }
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
                AttributesToSkip = FileAttributes.ReparsePoint
            });
        }
        catch { yield break; }

        var cutoff = DateTime.UtcNow.AddHours(-t.MinAgeHours);
        foreach (var f in files)
        {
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
            progress?.Report("Limpando: " + c.Name);
            try
            {
                CleanupResult r;
                switch (c.Kind)
                {
                    case CleanupKind.RecycleBin:
                        r = EmptyRecycleBin(c);
                        break;
                    case CleanupKind.WindowsUpdate:
                        ProcessUtil.Run("net.exe", "stop wuauserv /y", 60000);
                        ProcessUtil.Run("net.exe", "stop bits /y", 60000);
                        try { r = CleanTargets(c, progress, ct); }
                        finally
                        {
                            ProcessUtil.Run("net.exe", "start bits", 60000);
                            ProcessUtil.Run("net.exe", "start wuauserv", 60000);
                        }
                        break;
                    default:
                        r = CleanTargets(c, progress, ct);
                        break;
                }
                total.BytesFreed += r.BytesFreed;
                total.FilesDeleted += r.FilesDeleted;
                total.FilesSkipped += r.FilesSkipped;
                c.Status = r.FilesDeleted == 0 && r.FilesSkipped == 0
                    ? "Nada a limpar"
                    : Format.Bytes(r.BytesFreed) + " liberados" + (r.FilesSkipped > 0 ? " • " + r.FilesSkipped + " em uso (pulados)" : "");
                c.Failed = false;
                c.SizeBytes = Math.Max(0, c.SizeBytes - r.BytesFreed);
                c.FileCount = Math.Max(0, c.FileCount - r.FilesDeleted);
                c.IsSelected = false;
                Log.Info("Limpeza '" + c.Name + "': " + c.Status);
            }
            catch (OperationCanceledException) { throw; }
            catch (Exception ex)
            {
                c.Status = "Falhou: " + ex.Message;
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
                if ((++n & 255) == 0) progress?.Report("Limpando: " + c.Name + " (" + r.FilesDeleted + " arquivos)");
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
                RemoveEmptyDirectories(d, deleteRoot: true);
            if (deleteRoot && !Directory.EnumerateFileSystemEntries(root).Any())
                Directory.Delete(root);
        }
        catch { }
    }

    // ------------------------------------------------------------------------------------------------ lixeira

    [StructLayout(LayoutKind.Sequential, Pack = 4)]
    private struct SHQUERYRBINFO { public int cbSize; public long i64Size; public long i64NumItems; }

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    private static extern int SHQueryRecycleBinW(string? pszRootPath, ref SHQUERYRBINFO pSHQueryRBInfo);

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    private static extern int SHEmptyRecycleBinW(IntPtr hwnd, string? pszRootPath, uint dwFlags);

    private const uint SHERB_NOCONFIRMATION = 0x1, SHERB_NOPROGRESSUI = 0x2, SHERB_NOSOUND = 0x4;

    private static (long Bytes, int Items) RecycleBinInfo()
    {
        try
        {
            var info = new SHQUERYRBINFO { cbSize = Marshal.SizeOf<SHQUERYRBINFO>() };
            var hr = SHQueryRecycleBinW(null, ref info);
            return hr == 0 ? (info.i64Size, (int)Math.Min(int.MaxValue, info.i64NumItems)) : (0, 0);
        }
        catch { return (0, 0); }
    }

    private static CleanupResult EmptyRecycleBin(CleanupCategory c)
    {
        var (bytes, items) = RecycleBinInfo();
        if (items == 0) return new CleanupResult();
        var hr = SHEmptyRecycleBinW(IntPtr.Zero, null, SHERB_NOCONFIRMATION | SHERB_NOPROGRESSUI | SHERB_NOSOUND);
        if (hr != 0 && hr != unchecked((int)0x8000FFFF)) throw new InvalidOperationException("SHEmptyRecycleBin retornou 0x" + hr.ToString("X8"));
        return new CleanupResult { BytesFreed = bytes, FilesDeleted = items };
    }
}

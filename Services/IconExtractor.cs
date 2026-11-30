using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using LiberaEspaco.Models;
using LiberaEspaco.Native;

namespace LiberaEspaco.Services;

public static class IconExtractor
{
    public static ImageSource? GetIcon(InstalledApp app)
    {
        try
        {
            if (app.Kind == AppKind.StoreApp)
                return LoadStoreLogo(app);

            foreach (var (file, index) in Candidates(app))
            {
                var img = LoadFromFile(file, index);
                if (img is not null) return img;
            }
        }
        catch (Exception ex) { Log.Warn("Ícone indisponível para " + app.Name + ": " + ex.Message); }
        return null;
    }

    private static IEnumerable<(string File, int Index)> Candidates(InstalledApp app)
    {
        if (app.DisplayIcon.Length > 0)
        {
            var (file, index) = ParseIconSpec(app.DisplayIcon);
            if (file.Length > 0) yield return (file, index);
        }
        if (app.UninstallString.Length > 0)
        {
            var (exe, _) = CommandLine.Split(app.UninstallString);
            exe = Environment.ExpandEnvironmentVariables(exe);
            if (exe.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)
                && !exe.Contains("msiexec", StringComparison.OrdinalIgnoreCase)
                && !exe.Contains("rundll32", StringComparison.OrdinalIgnoreCase)
                && Path.IsPathRooted(exe))
                yield return (exe, 0);
        }
        if (app.InstallLocation.Length > 0 && Directory.Exists(app.InstallLocation))
        {
            string[] exes;
            try { exes = Directory.GetFiles(app.InstallLocation, "*.exe"); } catch { exes = []; }
            foreach (var exe in exes.Where(e => !IsGenericExe(Path.GetFileNameWithoutExtension(e))).Take(3))
                yield return (exe, 0);
        }
    }

    private static bool IsGenericExe(string name)
        => System.Text.RegularExpressions.Regex.IsMatch(name, @"^(unins\d*|uninst(all)?(er)?|setup|install(er)?|update(r)?|crash|report|helper|vc_?redist.*)$",
            System.Text.RegularExpressions.RegexOptions.IgnoreCase);

    public static (string File, int Index) ParseIconSpec(string spec)
    {
        var s = Environment.ExpandEnvironmentVariables(spec.Trim());
        var index = 0;
        var comma = s.LastIndexOf(',');
        if (comma > 0 && int.TryParse(s[(comma + 1)..].Trim(), out var idx))
        {
            index = idx;
            s = s[..comma];
        }
        s = s.Trim().Trim('"').Trim();
        if (s.Length == 0) return ("", 0);
        if (!Path.IsPathRooted(s))
        {
            // nomes como "app.exe" sem caminho: procura no PATH do sistema
            var found = (Environment.GetEnvironmentVariable("PATH") ?? "")
                .Split(';', StringSplitOptions.RemoveEmptyEntries)
                .Select(d => Path.Combine(d.Trim(), s))
                .FirstOrDefault(File.Exists);
            s = found ?? s;
        }
        return (s, index);
    }

    /// <summary>Ícone de um arquivo qualquer (exe, dll, atalho, documento).</summary>
    public static ImageSource? GetFileIcon(string path)
    {
        try
        {
            if (string.IsNullOrWhiteSpace(path)) return null;
            if (File.Exists(path)) return LoadFromFile(path, 0);
            if (Directory.Exists(path)) return ShellIcon(path);
        }
        catch { }
        return null;
    }

    private static ImageSource? LoadFromFile(string file, int index)
    {
        if (!File.Exists(file)) return null;
        var ext = Path.GetExtension(file).ToLowerInvariant();
        if (ext is ".png" or ".jpg" or ".jpeg" or ".bmp")
            return LoadBitmap(file);
        if (ext == ".ico")
            return LoadBitmap(file) ?? ExtractIcon(file, 0);

        return ExtractIcon(file, index) ?? (index != 0 ? ExtractIcon(file, 0) : null) ?? ShellIcon(file);
    }

    private static ImageSource? ExtractIcon(string file, int index)
    {
        var large = new IntPtr[1];
        var count = NativeMethods.ExtractIconExW(file, index, large, null, 1);
        if (count == 0 || large[0] == IntPtr.Zero) return null;
        try { return FromHIcon(large[0]); }
        finally { NativeMethods.DestroyIcon(large[0]); }
    }

    private static ImageSource? ShellIcon(string file)
    {
        var info = new NativeMethods.SHFILEINFO();
        var r = NativeMethods.SHGetFileInfoW(file, 0, ref info, (uint)System.Runtime.InteropServices.Marshal.SizeOf(info),
            NativeMethods.SHGFI_ICON | NativeMethods.SHGFI_LARGEICON);
        if (r == IntPtr.Zero || info.hIcon == IntPtr.Zero) return null;
        try { return FromHIcon(info.hIcon); }
        finally { NativeMethods.DestroyIcon(info.hIcon); }
    }

    private static ImageSource FromHIcon(IntPtr hIcon)
    {
        var src = Imaging.CreateBitmapSourceFromHIcon(hIcon, Int32Rect.Empty, BitmapSizeOptions.FromEmptyOptions());
        src.Freeze();
        return src;
    }

    private static ImageSource? LoadBitmap(string file)
    {
        try
        {
            var bmp = new BitmapImage();
            bmp.BeginInit();
            bmp.CacheOption = BitmapCacheOption.OnLoad;
            bmp.CreateOptions = BitmapCreateOptions.IgnoreColorProfile;
            bmp.DecodePixelWidth = 64;
            bmp.UriSource = new Uri(file, UriKind.Absolute);
            bmp.EndInit();
            bmp.Freeze();
            return bmp;
        }
        catch { return null; }
    }

    private static ImageSource? LoadStoreLogo(InstalledApp app)
    {
        if (app.InstallLocation.Length == 0 || !Directory.Exists(app.InstallLocation)) return null;
        var logo = app.DisplayIcon;
        if (logo.Length == 0) logo = Path.Combine(app.InstallLocation, "Assets", "StoreLogo.png");

        if (File.Exists(logo)) return LoadBitmap(logo);

        var dir = Path.GetDirectoryName(logo);
        var baseName = Path.GetFileNameWithoutExtension(logo);
        if (dir is null || !Directory.Exists(dir)) return null;

        string[] files;
        try { files = Directory.GetFiles(dir, baseName + "*.png"); } catch { return null; }
        var pick = files.FirstOrDefault(f => f.Contains("scale-200", StringComparison.OrdinalIgnoreCase))
                   ?? files.FirstOrDefault(f => f.Contains("targetsize-48", StringComparison.OrdinalIgnoreCase))
                   ?? files.FirstOrDefault(f => f.Contains("scale-100", StringComparison.OrdinalIgnoreCase))
                   ?? files.FirstOrDefault();
        return pick is null ? null : LoadBitmap(pick);
    }
}

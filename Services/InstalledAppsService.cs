using System.Diagnostics;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Xml.Linq;
using LiberaEspaco.Models;
using Microsoft.Win32;

namespace LiberaEspaco.Services;

public static partial class InstalledAppsService
{
    private static readonly (RegistryHive Hive, string Path, AppScope Scope, bool Is64)[] UninstallRoots =
    [
        (RegistryHive.LocalMachine, @"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall", AppScope.Machine, true),
        (RegistryHive.LocalMachine, @"SOFTWARE\WOW6432Node\Microsoft\Windows\CurrentVersion\Uninstall", AppScope.Machine, false),
        (RegistryHive.CurrentUser, @"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall", AppScope.User, true),
        (RegistryHive.CurrentUser, @"SOFTWARE\WOW6432Node\Microsoft\Windows\CurrentVersion\Uninstall", AppScope.User, false),
    ];

    [GeneratedRegex(@"\{[0-9A-Fa-f]{8}-[0-9A-Fa-f]{4}-[0-9A-Fa-f]{4}-[0-9A-Fa-f]{4}-[0-9A-Fa-f]{12}\}")]
    public static partial Regex GuidRegex();

    public static Task<List<InstalledApp>> GetProgramsAsync() => Task.Run(GetPrograms);

    public static List<InstalledApp> GetPrograms()
    {
        var result = new List<InstalledApp>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (var root in UninstallRoots)
        {
            using var baseKey = RegistryKey.OpenBaseKey(root.Hive, RegistryView.Registry64);
            using var uninstall = baseKey.OpenSubKey(root.Path);
            if (uninstall is null) continue;
            var hiveName = root.Hive == RegistryHive.LocalMachine ? "HKEY_LOCAL_MACHINE" : "HKEY_CURRENT_USER";

            foreach (var name in RegistryPath.SafeSubKeyNames(uninstall))
            {
                try
                {
                    using var k = uninstall.OpenSubKey(name);
                    if (k is null) continue;
                    var app = ReadEntry(k, hiveName + "\\" + root.Path + "\\" + name, root.Scope, root.Is64);
                    if (app is null) continue;
                    var dedupe = app.Name + "|" + app.Version;
                    if (!seen.Add(dedupe)) continue;
                    result.Add(app);
                }
                catch (Exception ex) { Log.Warn("Falha ao ler entrada " + name + ": " + ex.Message); }
            }
        }
        return result;
    }

    private static InstalledApp? ReadEntry(RegistryKey k, string fullPath, AppScope scope, bool is64)
    {
        var displayName = RegistryPath.ReadString(k, "DisplayName").Trim();
        if (displayName.Length == 0) return null;
        if (k.GetValue("SystemComponent") is int sc && sc == 1) return null;
        if (RegistryPath.ReadString(k, "ParentKeyName").Length > 0) return null;
        var releaseType = RegistryPath.ReadString(k, "ReleaseType");
        if (releaseType.Contains("Update", StringComparison.OrdinalIgnoreCase) || releaseType.Contains("Hotfix", StringComparison.OrdinalIgnoreCase)) return null;
        if (Regex.IsMatch(displayName, @"^(Security Update|Update|Hotfix) for ", RegexOptions.IgnoreCase)) return null;
        if (Regex.IsMatch(displayName, @"\(KB\d{6,}\)")) return null;

        var uninstall = RegistryPath.ReadString(k, "UninstallString").Trim();
        var quiet = RegistryPath.ReadString(k, "QuietUninstallString").Trim();
        var installLocation = Environment.ExpandEnvironmentVariables(RegistryPath.ReadString(k, "InstallLocation").Trim().Trim('"'));
        var displayIcon = RegistryPath.ReadString(k, "DisplayIcon").Trim();

        DateTime? installDate = null;
        var dateStr = RegistryPath.ReadString(k, "InstallDate").Trim();
        if (dateStr.Length == 8 && DateTime.TryParseExact(dateStr, "yyyyMMdd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var d))
            installDate = d;
        else if (installLocation.Length > 0 && Directory.Exists(installLocation))
        {
            try { installDate = Directory.GetCreationTime(installLocation); } catch { }
        }

        long size = 0;
        try
        {
            var raw = k.GetValue("EstimatedSize");
            if (raw is int kb && kb > 0) size = (long)kb * 1024;
            else if (raw is long kbl && kbl > 0) size = kbl * 1024;
        }
        catch { }

        var productCode = "";
        var m = GuidRegex().Match(uninstall.Length > 0 ? uninstall : Path.GetFileName(fullPath));
        if (m.Success) productCode = m.Value;
        var isMsi = (k.GetValue("WindowsInstaller") is int wi && wi == 1) || uninstall.Contains("msiexec", StringComparison.OrdinalIgnoreCase);

        return new InstalledApp
        {
            Name = displayName,
            Version = RegistryPath.ReadString(k, "DisplayVersion").Trim(),
            Publisher = RegistryPath.ReadString(k, "Publisher").Trim(),
            InstallLocation = installLocation,
            UninstallString = uninstall,
            QuietUninstallString = quiet,
            DisplayIcon = displayIcon,
            RegistryKey = fullPath,
            InstallDate = installDate,
            EstimatedSizeBytes = size,
            Kind = AppKind.Program,
            Scope = scope,
            Is64Bit = is64,
            IsWindowsInstaller = isMsi,
            ProductCode = productCode
        };
    }

    // ------------------------------------------------------------------ Microsoft Store

    private const string StoreScript =
        "[Console]::OutputEncoding=[Text.Encoding]::UTF8; " +
        "Get-AppxPackage | Where-Object { -not $_.IsFramework -and -not $_.IsResourcePackage -and -not $_.NonRemovable -and $_.SignatureKind -ne 'System' } | " +
        "Select-Object Name,PackageFullName,PackageFamilyName,Publisher,InstallLocation,@{N='Version';E={$_.Version.ToString()}},@{N='Architecture';E={$_.Architecture.ToString()}},@{N='SignatureKind';E={$_.SignatureKind.ToString()}} | " +
        "ConvertTo-Json -Compress -Depth 2";

    public static async Task<List<InstalledApp>> GetStoreAppsAsync(CancellationToken ct = default)
    {
        var list = new List<InstalledApp>();
        try
        {
            var psi = new ProcessStartInfo(ProcessUtil.SystemTool("powershell.exe"))
            {
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                StandardOutputEncoding = Encoding.UTF8
            };
            psi.ArgumentList.Add("-NoProfile");
            psi.ArgumentList.Add("-NonInteractive");
            psi.ArgumentList.Add("-ExecutionPolicy");
            psi.ArgumentList.Add("Bypass");
            psi.ArgumentList.Add("-Command");
            psi.ArgumentList.Add(StoreScript);

            using var p = Process.Start(psi);
            if (p is null) return list;
            var json = await p.StandardOutput.ReadToEndAsync(ct);
            await p.WaitForExitAsync(ct);
            json = json.Trim();
            if (json.Length == 0) return list;

            using var doc = JsonDocument.Parse(json);
            IEnumerable<JsonElement> items = doc.RootElement.ValueKind == JsonValueKind.Array
                ? doc.RootElement.EnumerateArray().ToList()
                : [doc.RootElement];

            foreach (var e in items)
            {
                var app = ReadStoreEntry(e);
                if (app is not null) list.Add(app);
            }
        }
        catch (OperationCanceledException) { }
        catch (Exception ex) { Log.Error("Falha ao listar apps da Microsoft Store", ex); }
        return list;
    }

    private static string Str(JsonElement e, string name)
        => e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() ?? "" : "";

    private static InstalledApp? ReadStoreEntry(JsonElement e)
    {
        var name = Str(e, "Name");
        if (name.Length == 0) return null;
        var fullName = Str(e, "PackageFullName");
        var family = Str(e, "PackageFamilyName");
        var location = Str(e, "InstallLocation");
        var publisherDn = Str(e, "Publisher");
        var publisher = ParseCn(publisherDn);

        var displayName = PrettifyPackageName(name);
        string? logo = null;
        DateTime? date = null;

        if (location.Length > 0 && Directory.Exists(location))
        {
            try { date = Directory.GetCreationTime(location); } catch { }
            try
            {
                var manifest = Path.Combine(location, "AppxManifest.xml");
                if (File.Exists(manifest))
                {
                    var doc = XDocument.Load(manifest);
                    XNamespace ns = doc.Root?.GetDefaultNamespace() ?? "";
                    var props = doc.Root?.Element(ns + "Properties");
                    var dn = props?.Element(ns + "DisplayName")?.Value?.Trim();
                    var pdn = props?.Element(ns + "PublisherDisplayName")?.Value?.Trim();
                    logo = props?.Element(ns + "Logo")?.Value?.Trim();
                    if (!string.IsNullOrEmpty(dn))
                    {
                        var resolved = dn.StartsWith("ms-resource:", StringComparison.OrdinalIgnoreCase)
                            ? ResolveMsResource(location, name, dn)
                            : dn;
                        if (!string.IsNullOrWhiteSpace(resolved)) displayName = resolved;
                    }
                    if (!string.IsNullOrEmpty(pdn) && !pdn.StartsWith("ms-resource:", StringComparison.OrdinalIgnoreCase))
                        publisher = pdn;
                }
            }
            catch (Exception ex) { Log.Warn("Manifesto ilegível para " + name + ": " + ex.Message); }
        }

        return new InstalledApp
        {
            Name = displayName,
            Version = Str(e, "Version"),
            Publisher = publisher,
            InstallLocation = location,
            DisplayIcon = logo is null ? "" : Path.Combine(location, logo),
            RegistryKey = "",
            InstallDate = date,
            EstimatedSizeBytes = 0,
            Kind = AppKind.StoreApp,
            Scope = AppScope.User,
            Is64Bit = !Str(e, "Architecture").Equals("X86", StringComparison.OrdinalIgnoreCase),
            PackageName = name,
            PackageFullName = fullName,
            PackageFamilyName = family
        };
    }

    private static string ParseCn(string dn)
    {
        var m = Regex.Match(dn, @"CN=([^,]+)");
        return m.Success ? m.Groups[1].Value.Trim().Trim('"') : dn;
    }

    private static string PrettifyPackageName(string packageName)
    {
        var last = packageName.Contains('.') ? packageName[(packageName.LastIndexOf('.') + 1)..] : packageName;
        var spaced = Regex.Replace(last, "(?<=[a-z0-9])(?=[A-Z])", " ");
        return spaced.Replace("_", " ").Trim();
    }

    [DllImport("shlwapi.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern int SHLoadIndirectString(string pszSource, StringBuilder pszOutBuf, int cchOutBuf, IntPtr ppvReserved);

    private static string? ResolveMsResource(string installLocation, string packageName, string resource)
    {
        try
        {
            var pri = Path.Combine(installLocation, "resources.pri");
            if (!File.Exists(pri)) return null;
            var body = resource["ms-resource:".Length..];
            string uri;
            if (body.StartsWith("//")) uri = "ms-resource:" + body;
            else if (body.StartsWith('/')) uri = "ms-resource://" + packageName + body;
            else uri = "ms-resource://" + packageName + "/Resources/" + body;

            var sb = new StringBuilder(512);
            var hr = SHLoadIndirectString("@{" + pri + "? " + uri + "}", sb, sb.Capacity, IntPtr.Zero);
            if (hr == 0 && sb.Length > 0) return sb.ToString();

            // alguns pacotes guardam o recurso fora de /Resources
            uri = "ms-resource://" + packageName + "/" + body.TrimStart('/');
            hr = SHLoadIndirectString("@{" + pri + "? " + uri + "}", sb.Clear(), sb.Capacity, IntPtr.Zero);
            return hr == 0 && sb.Length > 0 ? sb.ToString() : null;
        }
        catch { return null; }
    }
}

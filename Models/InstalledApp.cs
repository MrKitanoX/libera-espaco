using System.Windows.Media;
using LiberaEspaco.Infrastructure;

namespace LiberaEspaco.Models;

public enum AppKind { Program, StoreApp }
public enum AppScope { Machine, User }

public sealed class InstalledApp : ObservableObject
{
    public string Name { get; init; } = "";
    public string Version { get; init; } = "";
    public string Publisher { get; init; } = "";
    public string InstallLocation { get; init; } = "";
    public string UninstallString { get; init; } = "";
    public string QuietUninstallString { get; init; } = "";
    public string DisplayIcon { get; init; } = "";
    /// <summary>Caminho completo da chave de registro (ex.: HKEY_LOCAL_MACHINE\SOFTWARE\...\Uninstall\Foo).</summary>
    public string RegistryKey { get; init; } = "";
    public DateTime? InstallDate { get; init; }
    public long EstimatedSizeBytes { get; init; }
    public AppKind Kind { get; init; } = AppKind.Program;
    public AppScope Scope { get; init; } = AppScope.Machine;
    public bool Is64Bit { get; init; } = true;
    public bool IsWindowsInstaller { get; init; }
    public string ProductCode { get; init; } = "";

    // Microsoft Store
    public string PackageName { get; init; } = "";
    public string PackageFullName { get; init; } = "";
    public string PackageFamilyName { get; init; } = "";

    private bool _isChecked;
    /// <summary>Marcado para a desinstalação em lote.</summary>
    public bool IsChecked { get => _isChecked; set => Set(ref _isChecked, value); }

    private ImageSource? _icon;
    public ImageSource? Icon { get => _icon; set => Set(ref _icon, value); }

    public bool HasUninstaller => Kind == AppKind.StoreApp || !string.IsNullOrWhiteSpace(UninstallString);

    /// <summary>Entrada quebrada: desinstalador aponta para arquivo inexistente ou pasta de instalação sumiu.</summary>
    public bool IsBroken
    {
        get
        {
            if (Kind == AppKind.StoreApp) return false;
            if (string.IsNullOrWhiteSpace(UninstallString)) return true;
            var (exe, _) = CommandLine.Split(UninstallString);
            if (exe.Length > 0 && !exe.Contains("msiexec", StringComparison.OrdinalIgnoreCase)
                && !exe.Contains("rundll32", StringComparison.OrdinalIgnoreCase)
                && Path.IsPathRooted(exe) && !File.Exists(exe))
                return true;
            if (!string.IsNullOrWhiteSpace(InstallLocation) && Path.IsPathRooted(InstallLocation) && !Directory.Exists(InstallLocation))
                return true;
            return false;
        }
    }

    public bool IsMicrosoft => Publisher.Contains("Microsoft", StringComparison.OrdinalIgnoreCase);

    public string Initial => string.IsNullOrWhiteSpace(Name) ? "?" : Name.Trim()[..1].ToUpperInvariant();
    public string SizeText => EstimatedSizeBytes > 0 ? Format.Bytes(EstimatedSizeBytes) : "—";
    public string DateText => InstallDate?.ToString(L.T("dd/MM/yyyy")) ?? "—";
    public string KindText => Kind == AppKind.StoreApp ? L.T("Microsoft Store") : (Is64Bit ? L.T("Programa (64 bits)") : L.T("Programa (32 bits)"));
    public string ScopeText => Scope == AppScope.Machine ? L.T("Todos os usuários") : L.T("Usuário atual");
    public string PublisherText => string.IsNullOrWhiteSpace(Publisher) ? L.T("Fabricante desconhecido") : Publisher;
    public string VersionText => string.IsNullOrWhiteSpace(Version) ? "—" : Version;
    public string SearchBlob => (Name + " " + Publisher + " " + Version + " " + PackageName).ToLowerInvariant();

    public override string ToString() => Name;
}

public static class Format
{
    public static string Bytes(long bytes)
    {
        string[] units = ["B", "KB", "MB", "GB", "TB"];
        double v = bytes;
        int i = 0;
        while (v >= 1024 && i < units.Length - 1) { v /= 1024; i++; }
        return i == 0 ? v.ToString("0") + " " + units[i] : v.ToString("0.#") + " " + units[i];
    }
}

public static class CommandLine
{
    /// <summary>Separa "C:\x\unins000.exe" /SILENT em (exe, args), lidando com aspas e caminhos com espaço.</summary>
    public static (string Exe, string Args) Split(string commandLine)
    {
        var cmd = (commandLine ?? "").Trim();
        if (cmd.Length == 0) return ("", "");

        if (cmd[0] == '"')
        {
            var end = cmd.IndexOf('"', 1);
            if (end > 0) return (cmd[1..end], cmd[(end + 1)..].Trim());
            return (cmd.Trim('"'), "");
        }

        var idx = cmd.IndexOf(".exe", StringComparison.OrdinalIgnoreCase);
        if (idx > 0)
        {
            var exe = cmd[..(idx + 4)];
            return (exe.Trim(), cmd[(idx + 4)..].Trim());
        }

        var space = cmd.IndexOf(' ');
        return space > 0 ? (cmd[..space], cmd[(space + 1)..].Trim()) : (cmd, "");
    }
}

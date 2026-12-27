using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using Microsoft.Win32;

namespace LiberaEspaco.Services;

public sealed record DriverScan(IReadOnlyList<DriverDecision> Decisions, DriverUsage Usage, string Source);

public sealed record DriverRemoval(bool Ok, bool NeedsRestart, string Message, string BackupFolder);

/// <summary>Lista, exporta e remove pacotes da Driver Store. A decisão do que pode sair fica em <see cref="DriverRules"/>.</summary>
public static class DriverStoreService
{
    /// <summary>Tipo dos itens de driver no manifesto de backup.</summary>
    public const string BackupKind = "driver";

    internal delegate Task<(int Code, string Output)> ToolRunner(IReadOnlyList<string> args);

    private static string WindowsDir => Environment.GetFolderPath(Environment.SpecialFolder.Windows);
    private static string PnpUtil => Path.Combine(Environment.SystemDirectory, "pnputil.exe");

    // ------------------------------------------------------------------------------------------------ leitura

    /// <summary>Lê os pacotes e o que está em uso. Só leitura; não precisa de administrador.</summary>
    /// <param name="forceFallback">Ignora a lista do pnputil e lê os INFs direto (para conferir a alternativa do Windows 10).</param>
    public static Task<DriverScan> ScanAsync(CancellationToken ct = default, bool forceFallback = false) => Task.Run(async () =>
    {
        var driversXml = forceFallback ? null : await RunXmlAsync(["/enum-drivers"], ct);
        ct.ThrowIfCancellationRequested();
        var packages = driversXml is null ? null : DriverParsing.ParseDrivers(driversXml);
        var source = packages is null ? "INF" : "pnputil";
        packages ??= ReadFromInfFolder();

        var usage = new DriverUsage();
        var devicesXml = forceFallback ? null : await RunXmlAsync(["/enum-devices", "/drivers"], ct);
        usage.DevicesChecked = devicesXml is not null && DriverParsing.ParseDevices(devicesXml, usage);
        usage.RegistryChecked = ReadRegistryUsage(usage);
        ct.ThrowIfCancellationRequested();

        var complete = new List<DriverPackage>();
        foreach (var p in packages)
        {
            ct.ThrowIfCancellationRequested();
            complete.Add(AddStoreDetails(p));
        }
        return new DriverScan(DriverRules.Evaluate(complete, usage), usage, source);
    }, ct);

    /// <summary>
    /// Pede XML em arquivo: na saída padrão o pnputil usa a página de código do console e perde acentos.
    /// Devolve null no Windows que ainda não tem /format xml.
    /// </summary>
    private static async Task<string?> RunXmlAsync(string[] args, CancellationToken ct)
    {
        var dir = Path.Combine(Path.GetTempPath(), "LiberaEspaco-" + Guid.NewGuid().ToString("N"));
        var file = Path.Combine(dir, "out.xml");
        try
        {
            Directory.CreateDirectory(dir);
            var (code, _) = await RunAsync([.. args, "/format", "xml", "/output-file", file], TimeSpan.FromMinutes(2), ct);
            return code == 0 && File.Exists(file) ? await File.ReadAllTextAsync(file, Encoding.UTF8, ct) : null;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            Log.Warn("Drivers: pnputil não gerou a lista: " + ex.Message);
            return null;
        }
        finally
        {
            try { Directory.Delete(dir, true); } catch { }
        }
    }

    /// <summary>Alternativa para Windows sem /format xml: lê o cabeçalho de cada oemNN.inf pela SetupAPI.</summary>
    private static List<DriverPackage> ReadFromInfFolder()
    {
        var list = new List<DriverPackage>();
        foreach (var file in Directory.EnumerateFiles(Path.Combine(WindowsDir, "INF"), "oem*.inf"))
        {
            var name = Path.GetFileName(file);
            if (!DriverRules.IsValidPublishedName(name)) continue;
            var info = SetupApi.ReadVersionSection(file, ["Provider", "Class", "ClassGUID", "ExtensionId"]);
            // a SetupAPI só devolve a data do DriverVer; a versão vem do texto
            string driverVer;
            try { driverVer = DriverParsing.DriverVerLine(ReadInfText(file)); }
            catch (Exception ex) { Log.Warn("Drivers: não foi possível ler " + file + ": " + ex.Message); driverVer = ""; }
            var (date, version) = DriverParsing.ParseDriverVersion(driverVer);
            list.Add(new DriverPackage
            {
                PublishedName = name,
                OriginalName = Path.GetFileName(SetupApi.StoreLocation(name)),
                Provider = info["Provider"],
                ClassName = info["Class"],
                ClassGuid = info["ClassGUID"],
                ExtensionId = info["ExtensionId"],
                Date = date,
                Version = version
            });
        }
        return list;
    }

    private static DriverPackage AddStoreDetails(DriverPackage p)
    {
        if (!DriverRules.IsValidPublishedName(p.PublishedName)) return p;
        var inf = SetupApi.StoreLocation(p.PublishedName);
        var folder = inf.Length > 0 ? Path.GetDirectoryName(inf) ?? "" : "";
        if (folder.Length == 0 || !Directory.Exists(folder)) return p;
        bool? boot = null;
        try { boot = DriverParsing.HasBootStart(ReadInfText(inf)); }
        catch (Exception ex) { Log.Warn("Drivers: não foi possível ler " + inf + ": " + ex.Message); }
        return p with { StoreFolder = folder, SizeBytes = FolderSize(folder), BootStart = boot };
    }

    internal static string ReadInfText(string file)
    {
        var bytes = File.ReadAllBytes(file);
        if (bytes.Length >= 2 && bytes[0] == 0xFF && bytes[1] == 0xFE) return Encoding.Unicode.GetString(bytes, 2, bytes.Length - 2);
        if (bytes.Length >= 2 && bytes[0] == 0xFE && bytes[1] == 0xFF) return Encoding.BigEndianUnicode.GetString(bytes, 2, bytes.Length - 2);
        // UTF-16 sem marca: metade dos bytes é zero
        if (bytes.Length >= 4 && bytes[1] == 0 && bytes[3] == 0) return Encoding.Unicode.GetString(bytes);
        return Encoding.UTF8.GetString(bytes);
    }

    internal static long? FolderSize(string folder)
    {
        try { return new DirectoryInfo(folder).EnumerateFiles("*", SearchOption.AllDirectories).Sum(f => f.Length); }
        catch (Exception ex) { Log.Warn("Drivers: não foi possível medir " + folder + ": " + ex.Message); return null; }
    }

    /// <summary>
    /// Junta os INFs citados por dispositivos (Control\Class, presentes ou não), componentes de rede, impressoras e serviços.
    /// Devolve false se alguma das áreas principais não pôde ser lida.
    /// </summary>
    private static bool ReadRegistryUsage(DriverUsage usage)
    {
        const string control = @"SYSTEM\CurrentControlSet\Control\";
        try
        {
            using var hklm = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, RegistryView.Registry64);
            var devices = 0;
            using (var classes = hklm.OpenSubKey(control + "Class"))
            {
                if (classes is null) return false;
                foreach (var guid in classes.GetSubKeyNames())
                {
                    using var cls = classes.OpenSubKey(guid);
                    if (cls is null) continue;
                    // as instâncias são 0000, 0001…; "Properties" só o sistema abre
                    foreach (var instance in cls.GetSubKeyNames().Where(n => n.Length == 4 && n.All(char.IsAsciiDigit)))
                    {
                        using var k = cls.OpenSubKey(instance);
                        if (k?.GetValue("InfPath") is not string inf || inf.Length == 0) continue;
                        devices++;
                        usage.InstalledInfs.Add(Path.GetFileName(inf));
                        if (k.GetValue("DriverDesc") is string { Length: > 0 } desc && !desc.StartsWith('@')) usage.DeviceNames.TryAdd(Path.GetFileName(inf), desc);
                    }
                }
            }

            int services = 0;
            using (var root = hklm.OpenSubKey(@"SYSTEM\CurrentControlSet\Services"))
            {
                if (root is null) return false;
                foreach (var name in root.GetSubKeyNames())
                {
                    using var k = TryOpen(root, name);
                    if (k is null) continue;
                    services++;
                    AddPackageId(usage, RegistryPath.ReadString(k, "ImagePath"));
                    using var parameters = TryOpen(k, "Parameters");
                    AddPackageId(usage, RegistryPath.ReadString(parameters, "ServiceDll"));
                }
            }

            WalkInfPaths(hklm, control + "Network", usage, 4);
            WalkInfPaths(hklm, control + @"Print\Environments", usage, 5);
            return devices > 0 && services > 0;
        }
        catch (Exception ex)
        {
            Log.Error("Drivers: falha ao ler o que está em uso", ex);
            return false;
        }
    }

    private static void WalkInfPaths(RegistryKey root, string path, DriverUsage usage, int depth)
    {
        using var k = TryOpen(root, path);
        if (k is null) return;
        if (RegistryPath.ReadString(k, "InfPath") is { Length: > 0 } inf)
        {
            usage.InstalledInfs.Add(Path.GetFileName(inf));
            AddPackageId(usage, inf);
        }
        if (depth == 0) return;
        foreach (var child in k.GetSubKeyNames()) WalkInfPaths(k, child, usage, depth - 1);
    }

    private static RegistryKey? TryOpen(RegistryKey parent, string name)
    {
        try { return parent.OpenSubKey(name); }
        catch (System.Security.SecurityException) { return null; }
    }

    private static void AddPackageId(DriverUsage usage, string path)
    {
        if (DriverParsing.PackageIdFromPath(path) is { Length: > 0 } id) usage.PackageIds.Add(id);
    }

    // ------------------------------------------------------------------------------------------------ backup e remoção

    internal static string[] ExportArguments(string publishedName, string folder) => ["/export-driver", Checked(publishedName), folder];

    /// <summary>Sem /force e sem /uninstall: o Windows recusa um pacote em uso.</summary>
    internal static string[] DeleteArguments(string publishedName) => ["/delete-driver", Checked(publishedName)];

    internal static string[] RestoreArguments(string infFile) => ["/add-driver", infFile];

    private static string Checked(string publishedName) => DriverRules.IsValidPublishedName(publishedName)
        ? publishedName.ToLowerInvariant()
        : throw new ArgumentException("Nome de pacote inválido: " + publishedName);

    public static BackupSession NewBackupSession()
        => new(Path.Combine(Log.BackupDirectory, DateTime.Now.ToString("yyyyMMdd-HHmmss") + "_Drivers"), L.T("Drivers antigos"));

    /// <summary>Exporta, confere a cópia e só então remove.</summary>
    public static Task<DriverRemoval> RemoveAsync(DriverPackage p, BackupSession session)
        => RemoveAsync(p, session, args => RunAsync(args, TimeSpan.FromMinutes(10), CancellationToken.None));

    internal static async Task<DriverRemoval> RemoveAsync(DriverPackage p, BackupSession session, ToolRunner run)
    {
        DriverRemoval Fail(string message) => new(false, false, message, "");

        if (!DriverRules.IsValidPublishedName(p.PublishedName) || p.StoreFolder.Length == 0) return Fail(L.T("pacote inválido"));
        var relative = Path.GetFileNameWithoutExtension(p.PublishedName).ToLowerInvariant() + "_" + BackupSession.SafeFileName(Path.GetFileNameWithoutExtension(p.OriginalName), 60);
        var folder = Path.Combine(session.Folder, relative);
        if (Directory.Exists(folder)) return Fail(L.T("a pasta do backup já existe"));
        Directory.CreateDirectory(folder);

        var (code, output) = await run(ExportArguments(p.PublishedName, folder));
        if (code != 0 || !await Task.Run(() => IsCompleteCopy(p.StoreFolder, folder, p.OriginalName)))
        {
            Log.Warn("Drivers: backup de " + p.PublishedName + " falhou (código " + code + "): " + output);
            DiscardCopy(session, folder);
            return Fail(L.T("O backup não ficou completo, então o driver não foi removido."));
        }

        (code, output) = await run(DeleteArguments(p.PublishedName));
        // 3010 e 1641: removido, falta reiniciar
        if (code is not (0 or 3010 or 1641))
        {
            Log.Warn("Drivers: o Windows recusou remover " + p.PublishedName + " (código " + code + "): " + output);
            // no tempo esgotado não dá para saber se o driver saiu: a cópia fica
            if (code != -2) DiscardCopy(session, folder);
            return Fail(L.F("O Windows não removeu este driver (código {0}).", code));
        }

        session.Add(BackupKind, p.PublishedName, Path.Combine(relative, p.OriginalName), p.OriginalName + " " + p.Version + " (" + p.Provider + ")");
        session.Save();
        WriteInstructions(session.Folder);
        Log.Info("Drivers: removido " + p.PublishedName + " (" + p.OriginalName + " " + p.Version + "), backup em " + folder);
        return new DriverRemoval(true, code != 0, code != 0 ? L.T("Removido. Reinicie para concluir.") : L.T("Removido"), folder);
    }

    /// <summary>Todos os arquivos do pacote estão na cópia, com o mesmo tamanho. O .pnf é um cache que o Windows recria.</summary>
    internal static bool IsCompleteCopy(string storeFolder, string copyFolder, string originalName)
    {
        try
        {
            if (!File.Exists(Path.Combine(copyFolder, originalName))) return false;
            foreach (var source in new DirectoryInfo(storeFolder).EnumerateFiles("*", SearchOption.AllDirectories))
            {
                if (source.Extension.Equals(".pnf", StringComparison.OrdinalIgnoreCase)) continue;
                var copy = new FileInfo(Path.Combine(copyFolder, Path.GetRelativePath(storeFolder, source.FullName)));
                if (!copy.Exists || copy.Length != source.Length) return false;
            }
            return true;
        }
        catch (Exception ex)
        {
            Log.Warn("Drivers: não foi possível conferir o backup: " + ex.Message);
            return false;
        }
    }

    /// <summary>Apaga a cópia de um driver que continua instalado, e a sessão se ela ficou vazia.</summary>
    private static void DiscardCopy(BackupSession session, string folder)
    {
        try
        {
            Directory.Delete(folder, true);
            if (!Directory.EnumerateFileSystemEntries(session.Folder).Any()) Directory.Delete(session.Folder);
        }
        catch (Exception ex) { Log.Warn("Drivers: não foi possível apagar a cópia em " + folder + ": " + ex.Message); }
    }

    private static void WriteInstructions(string folder)
    {
        try
        {
            File.WriteAllText(Path.Combine(folder, "LEIA-ME.txt"),
                L.T("Para reinstalar um driver: abra a pasta dele, clique com o botão direito no arquivo .inf e escolha Instalar.\r\nOu, no Terminal como administrador: pnputil /add-driver \"caminho\\arquivo.inf\" /install"), new UTF8Encoding(true));
        }
        catch (Exception ex) { Log.Warn("Drivers: instruções não gravadas: " + ex.Message); }
    }

    /// <summary>Devolve um driver do backup à Driver Store, sem trocar o que está em uso. Para a página Backups.</summary>
    public static (bool Ok, string Message) Restore(string infFile)
    {
        if (!infFile.EndsWith(".inf", StringComparison.OrdinalIgnoreCase) || !Path.IsPathFullyQualified(infFile) || !File.Exists(infFile))
            return (false, L.T("arquivo de backup não encontrado"));
        var (code, output) = Task.Run(() => RunAsync(RestoreArguments(infFile), TimeSpan.FromMinutes(10), CancellationToken.None)).GetAwaiter().GetResult();
        // 259: o pacote já estava na Driver Store
        if (code is 0 or 259 or 3010) return (true, L.T("Driver devolvido ao Windows"));
        Log.Warn("Drivers: falha ao restaurar " + infFile + " (código " + code + "): " + output);
        return (false, L.F("O Windows recusou o driver (código {0}).", code));
    }

    private static async Task<(int Code, string Output)> RunAsync(IReadOnlyList<string> args, TimeSpan timeout, CancellationToken ct)
    {
        Encoding encoding;
        try { encoding = CodePagesEncodingProvider.Instance.GetEncoding((int)GetOEMCP()) ?? Encoding.UTF8; } catch { encoding = Encoding.UTF8; }
        var psi = new ProcessStartInfo(PnpUtil)
        {
            UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true,
            StandardOutputEncoding = encoding, StandardErrorEncoding = encoding, WorkingDirectory = Environment.SystemDirectory
        };
        foreach (var a in args) psi.ArgumentList.Add(a);
        using var p = Process.Start(psi) ?? throw new InvalidOperationException("pnputil");
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(ct);
        limit.CancelAfter(timeout);
        var stdout = p.StandardOutput.ReadToEndAsync(CancellationToken.None);
        var stderr = p.StandardError.ReadToEndAsync(CancellationToken.None);
        try { await p.WaitForExitAsync(limit.Token); }
        catch (OperationCanceledException)
        {
            try { p.Kill(true); } catch { }
            ct.ThrowIfCancellationRequested();
            return (-2, L.T("tempo esgotado"));
        }
        return (p.ExitCode, (await stdout + "\n" + await stderr).Trim());
    }

    [DllImport("kernel32.dll")]
    private static extern uint GetOEMCP();

    private static class SetupApi
    {
        private const uint InfNameIsAbsolute = 2;

        /// <summary>Caminho do INF original dentro da FileRepository; vazio se o Windows não souber.</summary>
        public static string StoreLocation(string publishedName)
        {
            var sb = new StringBuilder(1024);
            return SetupGetInfDriverStoreLocationW(publishedName, IntPtr.Zero, null, sb, (uint)sb.Capacity, out _) ? sb.ToString() : "";
        }

        /// <summary>Valores da seção [Version], já com os textos %Token% resolvidos.</summary>
        public static Dictionary<string, string> ReadVersionSection(string file, string[] keys)
        {
            var result = keys.ToDictionary(k => k, _ => "", StringComparer.OrdinalIgnoreCase);
            SetupGetInfInformationW(file, InfNameIsAbsolute, IntPtr.Zero, 0, out var size);
            if (size == 0) return result;
            var buffer = Marshal.AllocHGlobal((int)size);
            try
            {
                if (!SetupGetInfInformationW(file, InfNameIsAbsolute, buffer, size, out _)) return result;
                foreach (var key in keys)
                {
                    var sb = new StringBuilder(512);
                    if (SetupQueryInfVersionInformationW(buffer, 0, key, sb, (uint)sb.Capacity, out _)) result[key] = sb.ToString().Trim();
                }
                return result;
            }
            finally { Marshal.FreeHGlobal(buffer); }
        }

        [DllImport("setupapi.dll", CharSet = CharSet.Unicode, ExactSpelling = true, SetLastError = true)]
        private static extern bool SetupGetInfDriverStoreLocationW(string fileName, IntPtr platform, string? locale, StringBuilder buffer, uint size, out uint required);

        [DllImport("setupapi.dll", CharSet = CharSet.Unicode, ExactSpelling = true, SetLastError = true)]
        private static extern bool SetupGetInfInformationW(string infSpec, uint searchControl, IntPtr buffer, uint size, out uint required);

        [DllImport("setupapi.dll", CharSet = CharSet.Unicode, ExactSpelling = true, SetLastError = true)]
        private static extern bool SetupQueryInfVersionInformationW(IntPtr info, uint index, string key, StringBuilder buffer, uint size, out uint required);
    }
}

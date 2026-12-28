using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Security.AccessControl;
using System.Text;
using System.Text.Json;
using LiberaEspaco.Models;
using LiberaEspaco.Native;
using Microsoft.Win32;

namespace LiberaEspaco.Services;

/// <summary>Em que ponto a mudança está. Fica gravado para terminar ou desfazer se o PC desligar no meio.</summary>
public enum MoveStage { Copying, Switching, Done, CopyingBack, SwitchingBack }

public sealed class MovedFolder
{
    /// <summary>Endereço de sempre, que passa a ser um atalho para <see cref="Target"/>.</summary>
    public string Source { get; set; } = "";
    public string Target { get; set; } = "";
    public long Bytes { get; set; }
    public DateTime When { get; set; }
    public MoveStage Stage { get; set; }
}

public readonly record struct MoveProgress(string Text, double Percent);

/// <summary>Motivo pelo qual a pasta não pode ser movida, já em texto para o usuário.</summary>
public sealed class MoveException(string message) : Exception(message);

/// <summary>
/// Muda uma pasta de disco sem o programa perceber: copia, confere byte a byte, troca o endereço antigo por uma junção e só então apaga
/// o original. Enquanto a cópia não está conferida e a junção não funciona, o original não é tocado.
/// </summary>
public static class MoveFolderService
{
    /// <summary>Nome provisório do lado que está saindo ou chegando, na mesma pasta do definitivo.</summary>
    internal const string TempSuffix = ".libera-mover";
    private const long Margin = 1L << 30;

    /// <summary>Pasta na raiz do outro disco. O nome não lembra o de nenhum programa, para nenhuma varredura a confundir com sobra.</summary>
    internal const string Container = "Programas movidos";

    private static readonly object Gate = new();
    private static List<MovedFolder>? _known;
    private static readonly JsonSerializerOptions Options = new() { WriteIndented = true, PropertyNamingPolicy = JsonNamingPolicy.CamelCase };
    public static string FilePath => Path.Combine(Log.DataRoot, "moved-folders.json");

    // ------------------------------------------------------------------------------------------------ o que pode

    /// <summary>Discos fixos em NTFS: um removível desligado deixaria o programa sem os arquivos.</summary>
    public static List<DriveInfo> Destinations() => DriveInfo.GetDrives().Where(d =>
    {
        try { return d.DriveType == DriveType.Fixed && d.IsReady && d.DriveFormat == "NTFS"; }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return false; }
    }).ToList();

    private static readonly string[] Reserved = new[]
        {
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), "Microsoft"),
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Microsoft"),
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "Microsoft"),
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Packages"),
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "Common Files"),
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86), "Common Files"),
        };

    /// <summary>Recusa rápida, sem ler o conteúdo. Null se a pasta pode ser movida.</summary>
    public static string? WhyNot(string folder)
    {
        folder = folder.TrimEnd('\\');
        if (!Directory.Exists(folder)) return L.T("A pasta não existe mais.");
        if (folder.StartsWith(@"\\", StringComparison.Ordinal)) return L.T("Pastas de rede não podem ser movidas por aqui.");
        if (IsInsideMoved(folder) || HoldsMoved(folder)) return L.T("Esta pasta guarda programas que já foram movidos. Use \"Trazer de volta\" na lista.");
        if (DiskService.IsProtectedForDelete(folder) || Reserved.Any(r => DiskService.IsUnder(folder, r) || DiskService.IsUnder(r, folder)) || folder.Split('\\').Contains("XboxGames", StringComparer.OrdinalIgnoreCase))
            return L.T("Esta pasta é do Windows, do seu perfil ou da Microsoft Store e não pode ser movida por aqui.");
        if (DiskService.IsUnder(AppContext.BaseDirectory, folder) || DiskService.IsUnder(Log.DataRoot, folder)) return L.T("O próprio LiberaEspaço está nesta pasta.");
        for (var p = folder; Path.GetDirectoryName(p) is not null; p = Path.GetDirectoryName(p)!)
            if (Junction.IsLink(p)) return L.T("Esta pasta já é um atalho para outro lugar.");
        try { if (new DriveInfo(folder[..1]) is { DriveFormat: not "NTFS" }) return L.T("O disco desta pasta não usa o formato NTFS."); }
        catch (IOException) { return L.T("O disco desta pasta não respondeu."); }
        return ServiceInside(folder) is { } service ? L.F("O serviço \"{0}\" do Windows roda desta pasta.", service) : null;
    }

    /// <summary>Serviço ou driver que abre com o Windows, talvez antes de o outro disco estar pronto.</summary>
    private static string? ServiceInside(string folder)
    {
        using var root = Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Services");
        foreach (var name in root?.GetSubKeyNames() ?? [])
        {
            try
            {
                using var k = root!.OpenSubKey(name);
                var path = k?.GetValue("ImagePath") as string;
                if (!string.IsNullOrEmpty(path) && path.Contains(folder + "\\", StringComparison.OrdinalIgnoreCase)) return k?.GetValue("DisplayName") is string d && !d.StartsWith('@') ? d : name;
            }
            catch (Exception ex) when (ex is System.Security.SecurityException or UnauthorizedAccessException) { }
        }
        return null;
    }

    /// <summary>Programas abertos a partir da pasta.</summary>
    public static List<string> RunningFrom(string folder)
        => SystemUsage.RunningPaths().Where(p => DiskService.IsUnder(p, folder)).Select(Path.GetFileName).OfType<string>().Distinct(StringComparer.OrdinalIgnoreCase).ToList();

    /// <summary>D:\Programas movidos\Nome, com número se já existir.</summary>
    public static string TargetFor(string source, string drive)
    {
        var path = Path.Combine(drive, Container, Path.GetFileName(source.TrimEnd('\\')));
        for (var i = 2; ; i++)
        {
            var candidate = i == 2 ? path : path + " (" + (i - 1) + ")";
            if (!Directory.Exists(candidate) && !File.Exists(candidate) && !Directory.Exists(candidate + TempSuffix)) return candidate;
        }
    }

    // ------------------------------------------------------------------------------------------------ registro

    public static List<MovedFolder> Load(string? path = null)
    {
        path ??= FilePath;
        lock (Gate)
        {
            if (!File.Exists(path)) return [];
            try { return JsonSerializer.Deserialize<List<MovedFolder>>(File.ReadAllText(path, Encoding.UTF8), Options) ?? []; }
            catch (JsonException ex) { Log.Error("moved-folders.json ilegível", ex); return []; }
        }
    }

    /// <summary>Sem o registro gravado não dá para se recuperar de uma queda de energia: uma falha aqui interrompe a mudança.</summary>
    private static void Store(MovedFolder m, bool remove, string? path)
    {
        path ??= FilePath;
        lock (Gate)
        {
            var list = Load(path);
            list.RemoveAll(o => o.Source.Equals(m.Source, StringComparison.OrdinalIgnoreCase));
            if (!remove) list.Add(m);
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            var tmp = path + ".tmp";
            File.WriteAllText(tmp, JsonSerializer.Serialize(list, Options), Encoding.UTF8);
            File.Move(tmp, path, true);
            _known = null;
        }
    }

    // ------------------------------------------------------------------------------------------------ o que as outras páginas precisam saber

    /// <summary>Usado nos testes, que têm o próprio registro.</summary>
    internal static string? JournalOverride { get; set; }

    /// <summary>Pastas movidas, sem ler o arquivo a cada chamada: as varreduras perguntam por item.</summary>
    private static List<MovedFolder> Known()
    {
        lock (Gate) return _known ??= Load(JournalOverride);
    }

    internal static void Reload() { lock (Gate) _known = null; }

    private static bool IsContainer(string path) => Path.GetDirectoryName(path) is { Length: <= 3 } && Path.GetFileName(path).Equals(Container, StringComparison.OrdinalIgnoreCase);

    /// <summary>O caminho é, ou está dentro de, uma pasta movida. As varreduras por nome nunca oferecem nada daqui.</summary>
    public static bool IsInsideMoved(string path)
    {
        path = path.TrimEnd('\\');
        for (var p = path; !string.IsNullOrEmpty(p); p = Path.GetDirectoryName(p)) if (IsContainer(p)) return true;
        return Known().Any(m => DiskService.IsUnder(path, m.Target));
    }

    /// <summary>Apagar este caminho levaria junto uma pasta movida que ainda está em uso pelo endereço antigo.</summary>
    public static bool HoldsMoved(string path)
    {
        path = path.TrimEnd('\\');
        return IsContainer(path) || Known().Any(m => DiskService.IsUnder(m.Target, path) && (m.Stage != MoveStage.Done || Junction.PointsTo(m.Source, m.Target)));
    }

    /// <summary>Se o caminho é o atalho que ficou no lugar de uma pasta movida, para onde ele leva.</summary>
    public static string? TargetOfLink(string path)
        => Known().FirstOrDefault(m => m.Source.Equals(path.TrimEnd('\\'), StringComparison.OrdinalIgnoreCase) && Junction.PointsTo(m.Source, m.Target))?.Target;

    /// <summary>
    /// Onde estão, no outro disco, os arquivos de um programa instalado em <paramref name="install"/>. Source é o endereço antigo equivalente.
    /// Com o atalho funcionando, uma subpasta não entra: ela já é alcançada pelo endereço de sempre.
    /// </summary>
    public static List<(string Source, string Path)> FilesOf(string install)
    {
        install = install.TrimEnd('\\');
        var list = new List<(string, string)>();
        foreach (var m in Known().Where(m => m.Stage == MoveStage.Done))
        {
            if (DiskService.IsUnder(m.Source, install)) list.Add((m.Source, m.Target));
            else if (DiskService.IsUnder(install, m.Source) && !Junction.PointsTo(m.Source, m.Target)) list.Add((install, m.Target + install[m.Source.Length..]));
        }
        return list.Where(x => Directory.Exists(x.Item2)).ToList();
    }

    /// <summary>A pasta do outro disco foi apagada, ou o usuário desistiu dela: tira o atalho que apontava para lá e o registro.</summary>
    public static void Forget(string target, string? journal = null)
    {
        journal ??= JournalOverride;
        foreach (var m in Load(journal).Where(m => m.Target.Equals(target.TrimEnd('\\'), StringComparison.OrdinalIgnoreCase)))
        {
            if (Junction.PointsTo(m.Source, m.Target)) Directory.Delete(m.Source, false); // só o atalho
            Store(m, true, journal);
            RemoveEmptyContainer(m.Target);
            Log.Info("Pasta movida saiu da lista: " + m.Source + " -> " + m.Target);
        }
    }

    private static void RemoveEmptyContainer(string target)
    {
        try { if (Path.GetDirectoryName(target) is { } parent && IsContainer(parent) && Directory.Exists(parent) && !Directory.EnumerateFileSystemEntries(parent).Any()) Directory.Delete(parent, false); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { Log.Warn("Mover pasta: " + ex.Message); }
    }

    // ------------------------------------------------------------------------------------------------ ida

    /// <summary>Move a pasta. Se algo falhar ou o usuário cancelar, ela continua onde estava.</summary>
    public static MovedFolder Move(string source, string target, IProgress<MoveProgress>? progress, CancellationToken ct, string? journal = null)
    {
        source = Path.GetFullPath(source).TrimEnd('\\');
        var temp = source + TempSuffix;
        if (Directory.Exists(temp) || Directory.Exists(target)) throw new MoveException(L.F("Já existe uma pasta com o nome {0}.", Directory.Exists(temp) ? temp : target));
        var files = List(source, ct);
        var bytes = files.Files.Sum(f => f.Length);
        CheckSpace(target, bytes);

        var m = new MovedFolder { Source = source, Target = target, Bytes = bytes, When = DateTime.Now, Stage = MoveStage.Copying };
        Store(m, false, journal);
        try
        {
            CopyAndVerify(source, target, files, bytes, progress, ct);
            m.Stage = MoveStage.Switching;
            Store(m, false, journal);
            RenameOrExplain(source, temp); // o Windows recusa se algum arquivo estiver aberto
            try
            {
                if (!Same(files, List(temp, CancellationToken.None))) throw new MoveException(L.T("Algum programa mudou arquivos durante a cópia. Feche o que usa a pasta e tente de novo."));
                Junction.Create(source, target);
                if (!Junction.PointsTo(source, target) || Directory.EnumerateFileSystemEntries(source).Count() != Directory.EnumerateFileSystemEntries(target).Count())
                    throw new MoveException(L.T("O endereço antigo não funcionou no disco novo."));
            }
            catch
            {
                if (Junction.IsLink(source)) Directory.Delete(source, false);
                Directory.Move(temp, source);
                throw;
            }
        }
        catch
        {
            if (Directory.Exists(source) && !Junction.IsLink(source)) { DeleteTree(target); Store(m, true, journal); }
            throw;
        }
        progress?.Report(new(L.T("Liberando o espaço no disco antigo…"), -1));
        m.Stage = DeleteTree(temp) ? MoveStage.Done : MoveStage.Switching; // o que sobrar sai na próxima vez que a página abrir
        Store(m, false, journal);
        Log.Info("Pasta movida: " + source + " -> " + target + " (" + Format.Bytes(bytes) + ")");
        return m;
    }

    // ------------------------------------------------------------------------------------------------ volta

    /// <summary>Traz a pasta de volta para o endereço original. Se falhar, ela continua funcionando no outro disco.</summary>
    public static void MoveBack(MovedFolder m, IProgress<MoveProgress>? progress, CancellationToken ct, string? journal = null)
    {
        if (!Directory.Exists(m.Target)) throw new MoveException(L.T("Os arquivos não estão mais no outro disco."));
        // o desinstalador ou alguém apagou só o atalho: refaz, e a volta segue igual
        if (!Directory.Exists(m.Source) && !File.Exists(m.Source) && !Junction.IsLink(m.Source))
        {
            Directory.CreateDirectory(Path.GetDirectoryName(m.Source)!);
            Junction.Create(m.Source, m.Target);
        }
        if (!Junction.PointsTo(m.Source, m.Target)) throw new MoveException(L.T("O endereço antigo não aponta mais para a pasta movida."));
        string temp = m.Source + TempSuffix, leaving = m.Target + TempSuffix;
        if (Directory.Exists(temp) || Directory.Exists(leaving)) throw new MoveException(L.F("Já existe uma pasta com o nome {0}.", Directory.Exists(temp) ? temp : leaving));
        var files = List(m.Target, ct);
        var bytes = files.Files.Sum(f => f.Length);
        CheckSpace(temp, bytes);

        m.Stage = MoveStage.CopyingBack;
        Store(m, false, journal);
        try
        {
            CopyAndVerify(m.Target, temp, files, bytes, progress, ct);
            m.Stage = MoveStage.SwitchingBack;
            Store(m, false, journal);
            RenameOrExplain(m.Target, leaving);
            try
            {
                if (!Same(files, List(leaving, CancellationToken.None))) throw new MoveException(L.T("Algum programa mudou arquivos durante a cópia. Feche o que usa a pasta e tente de novo."));
                Directory.Delete(m.Source, false); // só a junção
                Directory.Move(temp, m.Source);
            }
            catch
            {
                Directory.Move(leaving, m.Target);
                if (!Directory.Exists(m.Source) && !Junction.IsLink(m.Source)) Junction.Create(m.Source, m.Target);
                throw;
            }
        }
        catch
        {
            if (Junction.PointsTo(m.Source, m.Target)) { DeleteTree(temp); m.Stage = MoveStage.Done; Store(m, false, journal); }
            throw;
        }
        progress?.Report(new(L.T("Liberando o espaço no disco antigo…"), -1));
        if (DeleteTree(leaving)) { Store(m, true, journal); RemoveEmptyContainer(m.Target); }
        Log.Info("Pasta trazida de volta: " + m.Target + " -> " + m.Source);
    }

    // ------------------------------------------------------------------------------------------------ recuperação

    /// <summary>Termina ou desfaz o que ficou pela metade (queda de energia, programa fechado à força). Devolve quantas pastas acertou.</summary>
    public static int Recover(string? journal = null)
    {
        var count = 0;
        foreach (var m in Load(journal).Where(m => m.Stage != MoveStage.Done))
        {
            try { if (RecoverOne(m, journal)) count++; }
            catch (Exception ex) { Log.Error("Não foi possível recuperar a mudança de " + m.Source, ex); }
        }
        return count;
    }

    private static bool RecoverOne(MovedFolder m, string? journal)
    {
        string temp = m.Source + TempSuffix, leaving = m.Target + TempSuffix;
        var real = Directory.Exists(m.Source) && !Junction.IsLink(m.Source);
        if (m.Stage is MoveStage.Copying or MoveStage.Switching)
        {
            // o original ainda existe, no lugar ou com o nome provisório: vale ele
            if (!real && !Junction.IsLink(m.Source) && Directory.Exists(temp)) { Directory.Move(temp, m.Source); real = true; }
            if (real)
            {
                if (!DeleteTree(m.Target)) return false;
                Store(m, true, journal);
            }
            else if (Junction.PointsTo(m.Source, m.Target) && Directory.Exists(m.Target))
            {
                if (!DeleteTree(temp)) return false;
                m.Stage = MoveStage.Done;
                Store(m, false, journal);
            }
            else return false;
        }
        else
        {
            if (Junction.IsLink(m.Source))
            {
                // a junção ainda está lá: o outro disco continua valendo
                if (!Directory.Exists(m.Target) && Directory.Exists(leaving)) Directory.Move(leaving, m.Target);
                if (!Directory.Exists(m.Target)) return false;
                if (!DeleteTree(temp)) return false;
                m.Stage = MoveStage.Done;
                Store(m, false, journal);
            }
            else
            {
                // só se chega aqui com a cópia de volta já conferida
                if (!real && Directory.Exists(temp)) { Directory.Move(temp, m.Source); real = true; }
                if (!real || !DeleteTree(leaving)) return false;
                Store(m, true, journal);
            }
        }
        Log.Info("Mudança interrompida acertada: " + m.Source);
        return true;
    }

    // ------------------------------------------------------------------------------------------------ peças

    internal sealed record Entry(string Relative, long Length, DateTime Written, DateTime Created, FileAttributes Attributes);
    internal sealed record Listing(IReadOnlyList<Entry> Files, IReadOnlyList<Entry> Folders);

    private const FileAttributes Kept = FileAttributes.ReadOnly | FileAttributes.Hidden | FileAttributes.System | FileAttributes.Archive | FileAttributes.NotContentIndexed;

    /// <summary>Tudo que há na pasta. Recusa o que não dá para copiar com segurança; uma pasta sem permissão de leitura também interrompe.</summary>
    internal static Listing List(string root, CancellationToken ct)
    {
        List<Entry> files = [], folders = [];
        foreach (var i in new DirectoryInfo(root).EnumerateFileSystemInfos("*", new EnumerationOptions { RecurseSubdirectories = true, AttributesToSkip = 0, IgnoreInaccessible = false }))
        {
            ct.ThrowIfCancellationRequested();
            if (FileKinds.IsCloudPlaceholder(i.Attributes)) throw new MoveException(L.F("Há arquivos que estão só na nuvem: {0}", i.FullName));
            if ((i.Attributes & FileAttributes.ReparsePoint) != 0) throw new MoveException(L.F("Há atalhos internos do Windows nesta pasta, que a cópia não preservaria: {0}", i.FullName));
            if ((i.Attributes & FileAttributes.Encrypted) != 0) throw new MoveException(L.F("Há arquivos criptografados pelo Windows: {0}", i.FullName));
            var rel = Path.GetRelativePath(root, i.FullName);
            if (i is FileInfo f) files.Add(new(rel, f.Length, f.LastWriteTimeUtc, f.CreationTimeUtc, f.Attributes & Kept));
            else folders.Add(new(rel, 0, i.LastWriteTimeUtc, i.CreationTimeUtc, i.Attributes & Kept));
        }
        return new(files, folders);
    }

    private static bool Same(Listing a, Listing b)
    {
        static HashSet<(string, long, DateTime)> Files(Listing l) => l.Files.Select(f => (f.Relative, f.Length, f.Written)).ToHashSet();
        return Files(a).SetEquals(Files(b)) && a.Folders.Select(f => f.Relative).ToHashSet().SetEquals(b.Folders.Select(f => f.Relative));
    }

    private static void CheckSpace(string target, long bytes)
    {
        var free = new DriveInfo(Path.GetPathRoot(Path.GetFullPath(target))!).AvailableFreeSpace;
        if (free < bytes + Margin) throw new MoveException(L.F("Não cabe: a pasta tem {0} e o disco de destino tem {1} livres.", Format.Bytes(bytes), Format.Bytes(free)));
    }

    private static void RenameOrExplain(string from, string to)
    {
        try { Directory.Move(from, to); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Log.Warn("Mover pasta: " + ex.Message);
            throw new MoveException(L.T("Algum programa está usando a pasta. Feche-o e tente de novo; nada foi mudado."));
        }
    }

    private static void CopyAndVerify(string source, string target, Listing list, long bytes, IProgress<MoveProgress>? progress, CancellationToken ct)
    {
        Directory.CreateDirectory(target);
        KeepPermissions(source, target);
        foreach (var d in list.Folders) Directory.CreateDirectory(Path.Combine(target, d.Relative));

        long done = 0;
        long clock = 0; // o primeiro aviso sai na hora, os outros a cada 200 ms
        void Report(string stage, long extra, double from)
        {
            if (Environment.TickCount64 - clock < 200) return;
            clock = Environment.TickCount64;
            progress?.Report(new(L.F(stage, Format.Bytes(done + extra), Format.Bytes(bytes)), from + (bytes == 0 ? 50 : 50.0 * (done + extra) / bytes)));
        }

        foreach (var f in list.Files)
        {
            CopyFile(Path.Combine(source, f.Relative), Path.Combine(target, f.Relative), n => Report("Copiando {0} de {1}…", n, 0), ct);
            File.SetCreationTimeUtc(Path.Combine(target, f.Relative), f.Created);
            done += f.Length;
        }
        done = 0;
        byte[] a = new byte[1 << 20], b = new byte[1 << 20];
        foreach (var f in list.Files)
        {
            if (!SameContent(Path.Combine(source, f.Relative), Path.Combine(target, f.Relative), a, b, n => Report("Conferindo {0} de {1}…", n, 50), ct))
                throw new MoveException(L.F("A cópia não ficou igual ao original: {0}. Nada foi mudado.", f.Relative));
            done += f.Length;
        }
        foreach (var f in list.Files.Where(f => (f.Attributes & FileAttributes.ReadOnly) != 0)) File.SetAttributes(Path.Combine(target, f.Relative), f.Attributes);
        // de dentro para fora: mexer numa subpasta muda a data da pasta de cima
        foreach (var d in list.Folders.OrderByDescending(d => d.Relative.Length))
        {
            var info = new DirectoryInfo(Path.Combine(target, d.Relative)) { CreationTimeUtc = d.Created, LastWriteTimeUtc = d.Written };
            if (d.Attributes != 0) info.Attributes = d.Attributes | FileAttributes.Directory;
        }
    }

    /// <summary>As permissões valiam por herança da pasta de cima; no disco novo passam a ser próprias, para continuar quem podia e quem não podia.</summary>
    private static void KeepPermissions(string source, string target)
    {
        try
        {
            var security = new DirectoryInfo(source).GetAccessControl(AccessControlSections.Access);
            security.SetAccessRuleProtection(true, true);
            new DirectoryInfo(target).SetAccessControl(security);
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException or PrivilegeNotHeldException)
        {
            throw new MoveException(L.T("O Windows não deixou copiar as permissões da pasta. Abra o LiberaEspaço como administrador."));
        }
    }

    private delegate uint CopyProgress(long total, long copied, long streamSize, long streamCopied, uint stream, uint reason, IntPtr source, IntPtr target, IntPtr data);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CopyFileExW(string source, string target, CopyProgress? progress, IntPtr data, IntPtr cancel, uint flags);

    /// <summary>Copia conteúdo, datas e atributos. Ao contrário de File.Copy, dá para cancelar no meio de um arquivo grande.</summary>
    private static void CopyFile(string source, string target, Action<long> report, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        CopyProgress callback = (_, copied, _, _, _, _, _, _, _) => { report(copied); return ct.IsCancellationRequested ? 1u : 0u; };
        const uint failIfExists = 1;
        if (CopyFileExW(Long(source), Long(target), callback, IntPtr.Zero, IntPtr.Zero, failIfExists)) { GC.KeepAlive(callback); return; }
        var error = Marshal.GetLastPInvokeError();
        ct.ThrowIfCancellationRequested();
        throw new MoveException(L.F("Não foi possível copiar {0}: {1}", source, new Win32Exception(error).Message));
    }

    private static string Long(string path) => path.StartsWith(@"\\", StringComparison.Ordinal) ? path : @"\\?\" + path;

    private static bool SameContent(string left, string right, byte[] a, byte[] b, Action<long> report, CancellationToken ct)
    {
        using var x = new FileStream(left, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, 1, FileOptions.SequentialScan);
        using var y = new FileStream(right, FileMode.Open, FileAccess.Read, FileShare.Read, 1, FileOptions.SequentialScan);
        if (x.Length != y.Length) return false;
        while (true)
        {
            ct.ThrowIfCancellationRequested();
            var n = x.ReadAtLeast(a, a.Length, throwOnEndOfStream: false);
            if (y.ReadAtLeast(b, b.Length, throwOnEndOfStream: false) != n || !a.AsSpan(0, n).SequenceEqual(b.AsSpan(0, n))) return false;
            if (n < a.Length) return true;
            report(x.Position);
        }
    }

    /// <summary>Apaga uma pasta que é só nossa (cópia incompleta ou original já conferido). Links são removidos sem entrar neles. False se algo sobrou.</summary>
    private static bool DeleteTree(string path)
    {
        if (!Directory.Exists(path)) return true;
        try
        {
            if (Junction.IsLink(path)) { Directory.Delete(path, false); return true; }
            foreach (var f in Directory.EnumerateFiles(path, "*", new EnumerationOptions { RecurseSubdirectories = true, IgnoreInaccessible = true, AttributesToSkip = FileAttributes.ReparsePoint }))
                if ((File.GetAttributes(f) & FileAttributes.ReadOnly) != 0) File.SetAttributes(f, FileAttributes.Normal);
            Directory.Delete(path, true);
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Log.Warn("Mover pasta: sobrou parte de " + path + ": " + ex.Message);
            return false;
        }
    }
}

using System.Runtime.InteropServices;
using System.Security.Cryptography;
using LiberaEspaco.Infrastructure;
using LiberaEspaco.Models;

namespace LiberaEspaco.Services;

// ==================================================================================================== analisador de disco

public sealed class DiskNode : ObservableObject
{
    public string Name { get; init; } = "";
    public DiskNode? Parent { get; set; }
    public bool IsDirectory { get; init; }
    /// <summary>Nó que agrupa os arquivos pequenos de uma pasta ("312 outros arquivos").</summary>
    public bool IsAggregate { get; init; }
    public long Size { get; set; }
    public int FileCount { get; set; }
    public int FolderCount { get; set; }
    public DateTime Modified { get; init; }
    public List<DiskNode> Children { get; } = [];
    /// <summary>Raiz da varredura: o caminho completo dela.</summary>
    public string RootPath { get; init; } = "";

    public string FullPath
    {
        get
        {
            if (Parent is null) return RootPath.Length > 0 ? RootPath : Name;
            if (IsAggregate) return Parent.FullPath;
            return Path.Combine(Parent.FullPath, Name);
        }
    }

    public double PercentOfParent => Parent is null || Parent.Size <= 0 ? 100 : Size * 100.0 / Parent.Size;
    public string SizeText => Format.Bytes(Size);
    public string PercentText => PercentOfParent >= 0.1 ? PercentOfParent.ToString("0.0") + "%" : "<" + 0.1.ToString("0.0") + "%";
    public string Detail => IsAggregate ? L.T("arquivos menores desta pasta")
        : IsDirectory ? FileCount.ToString("N0") + L.T(" arquivos") + (FolderCount > 0 ? " • " + FolderCount.ToString("N0") + L.T(" pastas") : "")
        : Modified.ToString("dd/MM/yyyy");
    public string Glyph => IsAggregate ? "\uE8B7" : IsDirectory ? "\uE8B7" : FileKinds.Glyph(Name);
    /// <summary>Caminho completo e detalhes, para a dica da linha.</summary>
    public string Hint => FullPath + "\n" + Detail;
    public bool CanOpen => IsDirectory && !IsAggregate && Children.Count > 0;

    public void Refresh()
    {
        OnPropertyChanged(nameof(Size));
        OnPropertyChanged(nameof(SizeText));
        OnPropertyChanged(nameof(PercentOfParent));
        OnPropertyChanged(nameof(PercentText));
        OnPropertyChanged(nameof(Detail));
        OnPropertyChanged(nameof(Hint));
    }
}

public static class FileKinds
{
    private static readonly HashSet<string> Video = new(StringComparer.OrdinalIgnoreCase) { ".mp4", ".mkv", ".avi", ".mov", ".wmv", ".webm", ".m4v", ".flv", ".ts", ".mts" };
    private static readonly HashSet<string> Audio = new(StringComparer.OrdinalIgnoreCase) { ".mp3", ".flac", ".wav", ".aac", ".ogg", ".m4a", ".wma", ".opus" };
    private static readonly HashSet<string> Image = new(StringComparer.OrdinalIgnoreCase) { ".jpg", ".jpeg", ".png", ".gif", ".bmp", ".webp", ".heic", ".tif", ".tiff", ".raw", ".cr2", ".nef", ".psd" };
    private static readonly HashSet<string> Archive = new(StringComparer.OrdinalIgnoreCase) { ".zip", ".rar", ".7z", ".tar", ".gz", ".bz2", ".xz", ".tgz", ".cab", ".zst" };
    private static readonly HashSet<string> DiskImage = new(StringComparer.OrdinalIgnoreCase) { ".iso", ".img", ".vhd", ".vhdx", ".vmdk", ".wim", ".esd", ".dmg" };
    private static readonly HashSet<string> Installer = new(StringComparer.OrdinalIgnoreCase) { ".exe", ".msi", ".msix", ".msixbundle", ".appx", ".appxbundle" };
    private static readonly HashSet<string> Document = new(StringComparer.OrdinalIgnoreCase) { ".pdf", ".doc", ".docx", ".xls", ".xlsx", ".ppt", ".pptx", ".txt", ".odt", ".epub" };

    public static string Kind(string name)
    {
        var ext = Path.GetExtension(name);
        if (Video.Contains(ext)) return "video";
        if (Audio.Contains(ext)) return "audio";
        if (Image.Contains(ext)) return "image";
        if (Archive.Contains(ext)) return "archive";
        if (DiskImage.Contains(ext)) return "diskimage";
        if (Installer.Contains(ext)) return "installer";
        if (Document.Contains(ext)) return "document";
        return "other";
    }

    public static string KindText(string kind) => kind switch
    {
        "video" => L.T("Vídeo"),
        "audio" => L.T("Áudio"),
        "image" => L.T("Imagem"),
        "archive" => L.T("Compactado"),
        "diskimage" => L.T("Imagem de disco"),
        "installer" => L.T("Instalador"),
        "document" => L.T("Documento"),
        _ => L.T("Outro")
    };

    public static string Glyph(string name) => Kind(name) switch
    {
        "video" => "\uE714",
        "audio" => "\uE8D6",
        "image" => "\uEB9F",
        "archive" => "\uF012",
        "diskimage" => "\uE958",
        "installer" => "\uE7B8",
        "document" => "\uE8A5",
        _ => "\uE7C3"
    };

    /// <summary>Arquivos "só na nuvem" (OneDrive etc.): ler o conteúdo dispararia o download.</summary>
    public static bool IsCloudPlaceholder(FileAttributes a) => ((int)a & (0x1000 | 0x40000 | 0x400000)) != 0;
}

public static class PathText
{
    /// <summary>Encurta pelo começo, numa barra: o fim do caminho é o que diferencia uma pasta da outra.</summary>
    public static string Tail(string path, int max = 72)
    {
        if (path.Length <= max) return path;
        var cut = path.IndexOf('\\', path.Length - max);
        return "…" + (cut >= 0 && cut < path.Length - 1 ? path[cut..] : path[^max..]);
    }
}

public sealed class DiskScanProgress
{
    public long Files;
    public long Bytes;
    public string Current = "";
}

public static class DiskService
{
    private const int MaxFilesPerFolder = 40;

    private static readonly string Windows = Environment.GetFolderPath(Environment.SpecialFolder.Windows).TrimEnd('\\');

    /// <summary>Pastas do Windows e do perfil: nem elas nem as pastas que as contêm podem ser apagadas.</summary>
    private static readonly string[] ProtectedFolders = new[]
        {
            Environment.SpecialFolder.Windows, Environment.SpecialFolder.ProgramFiles, Environment.SpecialFolder.ProgramFilesX86,
            Environment.SpecialFolder.CommonProgramFiles, Environment.SpecialFolder.CommonProgramFilesX86,
            Environment.SpecialFolder.CommonApplicationData, Environment.SpecialFolder.UserProfile, Environment.SpecialFolder.LocalApplicationData,
            Environment.SpecialFolder.ApplicationData, Environment.SpecialFolder.MyDocuments, Environment.SpecialFolder.Desktop,
            Environment.SpecialFolder.MyPictures, Environment.SpecialFolder.MyVideos, Environment.SpecialFolder.MyMusic,
            Environment.SpecialFolder.Programs, Environment.SpecialFolder.CommonPrograms, Environment.SpecialFolder.Startup, Environment.SpecialFolder.CommonStartup,
        }.Select(Environment.GetFolderPath)
        .Append(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Downloads"))
        .Append(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Packages"))
        .Append(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "AppData", "LocalLow"))
        .Append(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), "Microsoft"))
        .Where(p => p.Length > 0).Select(p => p.TrimEnd('\\')).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();

    private static readonly HashSet<string> ProtectedNames = new(StringComparer.OrdinalIgnoreCase)
    {
        "pagefile.sys", "hiberfil.sys", "swapfile.sys", "DumpStack.log.tmp", "bootmgr", "System Volume Information", "$Recycle.Bin", "WindowsApps", "Recovery"
    };

    /// <summary>O caminho é a pasta ou está dentro dela ("C:\Windows.old" não está dentro de "C:\Windows").</summary>
    public static bool IsUnder(string path, string folder)
    {
        var f = folder.TrimEnd('\\');
        return f.Length > 0 && path.StartsWith(f, StringComparison.OrdinalIgnoreCase) && (path.Length == f.Length || path[f.Length] == '\\');
    }

    public static bool IsInWindowsFolder(string path) => IsUnder(path, Windows);

    /// <summary>Itens que nunca devem ser apagados pelo analisador, arquivos grandes ou duplicados.</summary>
    public static bool IsProtectedForDelete(string path)
    {
        var p = path.TrimEnd('\\');
        var root = Path.GetPathRoot(path)?.TrimEnd('\\') ?? "";
        if (p.Length == 0 || p.Equals(root, StringComparison.OrdinalIgnoreCase)) return true;
        if (IsInWindowsFolder(p)) return true;
        if (MoveFolderService.HoldsMoved(p)) return true;
        // a própria pasta ou uma que a contém: apagar "AppData" ou "Users" levaria junto as pastas protegidas
        if (ProtectedFolders.Any(f => IsUnder(f, p))) return true;
        // outros usuários do PC: C:\Users\Fulano
        if (Path.GetDirectoryName(p) is { } parent && ProtectedFolders.Length > 0
            && parent.Equals(Path.GetDirectoryName(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile)), StringComparison.OrdinalIgnoreCase)) return true;
        // itens de sistema na raiz da unidade, e tudo que está dentro deles
        var rest = p.Length > root.Length ? p[root.Length..].TrimStart('\\') : "";
        var first = rest.Split('\\', 2)[0];
        return ProtectedNames.Contains(first) || p.Split('\\').Any(s => s.Equals("WindowsApps", StringComparison.OrdinalIgnoreCase));
    }

    public static Task<DiskNode> ScanAsync(string root, DiskScanProgress progress, CancellationToken ct) => Task.Run(() =>
    {
        var rootInfo = new DirectoryInfo(root);
        if (!rootInfo.Exists) throw new DirectoryNotFoundException(L.F("A pasta {0} não existe ou não pode ser lida.", root));
        var node = new DiskNode { Name = root, RootPath = root.TrimEnd('\\') + (root.Length <= 3 ? "\\" : ""), IsDirectory = true, Modified = SafeTime(rootInfo) };
        ScanDirectory(rootInfo, node, progress, ct, parallelDepth: 2);
        return node;
    }, ct);

    private static DateTime SafeTime(FileSystemInfo i) { try { return i.LastWriteTime; } catch { return DateTime.MinValue; } }

    private static readonly EnumerationOptions Opts = new()
    {
        IgnoreInaccessible = true,
        RecurseSubdirectories = false,
        AttributesToSkip = 0,
        ReturnSpecialDirectories = false
    };

    private static void ScanDirectory(DirectoryInfo dir, DiskNode node, DiskScanProgress progress, CancellationToken ct, int parallelDepth)
    {
        ct.ThrowIfCancellationRequested();
        var subdirs = new List<DirectoryInfo>();
        var files = new List<FileInfo>();
        try
        {
            foreach (var e in dir.EnumerateFileSystemInfos("*", Opts))
            {
                if ((e.Attributes & FileAttributes.ReparsePoint) != 0) continue; // junções e links: não contar duas vezes
                if (e is DirectoryInfo d) subdirs.Add(d);
                else if (e is FileInfo f) files.Add(f);
            }
        }
        catch { }

        long fileBytes = 0;
        var fileNodes = new List<DiskNode>(files.Count);
        foreach (var f in files)
        {
            long len;
            // arquivo só na nuvem mostra o tamanho cheio, mas não ocupa espaço neste disco
            try { len = FileKinds.IsCloudPlaceholder(f.Attributes) ? 0 : f.Length; } catch { continue; }
            fileBytes += len;
            fileNodes.Add(new DiskNode { Name = f.Name, IsDirectory = false, Size = len, Modified = SafeTime(f), Parent = node });
        }
        Interlocked.Add(ref progress.Files, files.Count);
        Interlocked.Add(ref progress.Bytes, fileBytes);
        progress.Current = dir.FullName;

        var dirNodes = subdirs.Select(d => new DiskNode { Name = d.Name, IsDirectory = true, Modified = SafeTime(d), Parent = node }).ToList();
        if (parallelDepth > 0 && dirNodes.Count > 1)
        {
            Parallel.For(0, dirNodes.Count, new ParallelOptions { CancellationToken = ct, MaxDegreeOfParallelism = Math.Max(2, Environment.ProcessorCount) },
                i => ScanDirectory(subdirs[i], dirNodes[i], progress, ct, parallelDepth - 1));
        }
        else
        {
            for (var i = 0; i < dirNodes.Count; i++) ScanDirectory(subdirs[i], dirNodes[i], progress, ct, parallelDepth - 1);
        }

        node.Size = fileBytes + dirNodes.Sum(d => d.Size);
        node.FileCount = files.Count + dirNodes.Sum(d => d.FileCount);
        node.FolderCount = dirNodes.Count + dirNodes.Sum(d => d.FolderCount);

        // mantém só os maiores arquivos de cada pasta; o resto vira um nó agregado
        fileNodes.Sort((a, b) => b.Size.CompareTo(a.Size));
        var kept = fileNodes.Take(MaxFilesPerFolder).ToList();
        var rest = fileNodes.Skip(MaxFilesPerFolder).ToList();
        node.Children.AddRange(dirNodes);
        node.Children.AddRange(kept);
        if (rest.Count > 0)
            node.Children.Add(new DiskNode { Name = rest.Count.ToString("N0") + L.T(" outros arquivos"), IsAggregate = true, Size = rest.Sum(r => r.Size), FileCount = rest.Count, Parent = node });
        node.Children.Sort((a, b) => b.Size.CompareTo(a.Size));
    }

    /// <summary>Remove o nó da árvore e desconta o tamanho dos ancestrais.</summary>
    public static void Detach(DiskNode n)
    {
        var parent = n.Parent;
        if (parent is null) return;
        parent.Children.Remove(n);
        for (var p = parent; p is not null; p = p.Parent)
        {
            p.Size -= n.Size;
            p.FileCount -= n.IsDirectory ? n.FileCount : 1;
            if (n.IsDirectory) p.FolderCount -= 1 + n.FolderCount;
            p.Refresh();
        }
    }
}

// ==================================================================================================== arquivos grandes e antigos

public sealed class FileHit : ObservableObject, ICheckable
{
    public string Path { get; init; } = "";
    public string Name => System.IO.Path.GetFileName(Path);
    public string Folder => System.IO.Path.GetDirectoryName(Path) ?? "";
    public string FolderText => PathText.Tail(Folder);
    public long Size { get; init; }
    public DateTime Modified { get; init; }
    public string Kind => FileKinds.Kind(Path);
    public string KindText => FileKinds.KindText(Kind);
    public string Glyph => FileKinds.Glyph(Path);
    public string SizeText => Format.Bytes(Size);
    public string ModifiedText => Modified.ToString("dd/MM/yyyy");
    public string AgeText => Age(Modified);

    /// <summary>"hoje", "1 dia", "3 meses", "2 anos".</summary>
    internal static string Age(DateTime when)
    {
        var days = Math.Max(0, (int)(DateTime.Now - when).TotalDays);
        return days < 1 ? L.T("hoje")
            : days < 60 ? L.P(days, "{0} dia", "{0} dias")
            : days < 730 ? L.F("{0} meses", days / 30)
            : L.F("{0} anos", days / 365);
    }

    private bool _isSelected;
    public bool IsSelected { get => _isSelected; set => Set(ref _isSelected, value); }

    private string _status = "";
    public string Status { get => _status; set => Set(ref _status, value); }

    private bool _failed;
    public bool Failed { get => _failed; set => Set(ref _failed, value); }
}

public static class LargeFilesService
{
    public static Task<List<FileHit>> ScanAsync(IReadOnlyList<string> folders, long minBytes, int minAgeDays, string kindFilter,
        IProgress<string>? progress, CancellationToken ct) => Task.Run(() =>
    {
        var hits = new List<FileHit>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var cutoff = DateTime.Now.AddDays(-minAgeDays);
        var count = 0L;
        foreach (var folder in folders.Where(Directory.Exists))
        {
            var stack = new Stack<string>();
            stack.Push(folder);
            while (stack.Count > 0)
            {
                ct.ThrowIfCancellationRequested();
                var dir = stack.Pop();
                if (DiskService.IsInWindowsFolder(dir) || ExclusionService.IsExcluded(dir)) continue;
                IEnumerable<FileSystemInfo> entries;
                try { entries = new DirectoryInfo(dir).EnumerateFileSystemInfos("*", new EnumerationOptions { IgnoreInaccessible = true, AttributesToSkip = 0 }).ToList(); }
                catch { continue; }
                foreach (var e in entries)
                {
                    if ((e.Attributes & FileAttributes.ReparsePoint) != 0) continue;
                    if (e is DirectoryInfo d) { stack.Push(d.FullName); continue; }
                    if (e is not FileInfo f) continue;
                    if ((++count & 4095) == 0) progress?.Report(L.T("Procurando… ") + count.ToString("N0") + L.T(" arquivos verificados"));
                    if (FileKinds.IsCloudPlaceholder(f.Attributes)) continue;
                    long len;
                    try { len = f.Length; } catch { continue; }
                    if (len < minBytes || ExclusionService.IsExcluded(f.FullName)) continue;
                    DateTime mod;
                    try { mod = f.LastWriteTime; } catch { continue; }
                    if (minAgeDays > 0 && mod > cutoff) continue;
                    if (kindFilter != "all" && FileKinds.Kind(f.Name) != kindFilter) continue;
                    if (DiskService.IsProtectedForDelete(f.FullName) || !seen.Add(f.FullName)) continue;
                    hits.Add(new FileHit { Path = f.FullName, Size = len, Modified = mod });
                }
            }
        }
        return hits.OrderByDescending(h => h.Size).ToList();
    }, ct);
}

// ==================================================================================================== duplicados

public sealed class DuplicateFile : ObservableObject, ICheckable
{
    public DuplicateGroup Group { get; init; } = null!;
    public string Path { get; init; } = "";
    public string Name => System.IO.Path.GetFileName(Path);
    public string Folder => System.IO.Path.GetDirectoryName(Path) ?? "";
    /// <summary>Onde está a cópia; com o nome do arquivo só quando ele é diferente do título do grupo.</summary>
    public string Where => PathText.Tail(Name.Equals(Group.Title, StringComparison.OrdinalIgnoreCase) ? Folder : Path);
    public DateTime Modified { get; init; }
    public string ModifiedText => Modified.ToString(L.T("dd/MM/yyyy HH:mm"));

    private bool _isSelected;
    public bool IsSelected { get => _isSelected; set { if (Set(ref _isSelected, value)) Group.Changed(); } }

    private string _status = "";
    public string Status { get => _status; set => Set(ref _status, value); }

    private bool _failed;
    public bool Failed { get => _failed; set => Set(ref _failed, value); }

    /// <summary>Já foi para a Lixeira: não conta mais como cópia existente.</summary>
    public bool Removed { get; set; }
}

public sealed class DuplicateGroup : ObservableObject
{
    public long Size { get; init; }
    public string Hash { get; init; } = "";
    public List<DuplicateFile> Files { get; } = [];
    public event Action? SelectionChanged;

    /// <summary>Cópias que ainda existem.</summary>
    public IEnumerable<DuplicateFile> Live => Files.Where(f => !f.Removed);
    public long Recoverable => Size * Math.Max(0, Live.Count() - 1);
    public string Title => Live.FirstOrDefault()?.Name ?? "";
    public string Info => L.F("{0} cópias de {1}", Live.Count(), Format.Bytes(Size));
    public string Header => Live.Count() + L.T(" cópias de \"") + Title + "\" • " + Format.Bytes(Size) + L.T(" cada • ") + Format.Bytes(Recoverable) + L.T(" recuperáveis");
    public bool AllSelected => Live.Any() && Live.All(f => f.IsSelected);
    public string Warning => AllSelected ? L.T("Todas as cópias estão marcadas: este grupo será ignorado para não perder o arquivo.") : "";

    internal void Changed()
    {
        OnPropertyChanged(nameof(AllSelected));
        OnPropertyChanged(nameof(Warning));
        SelectionChanged?.Invoke();
    }

    public void Refresh() { OnPropertyChanged(nameof(Header)); OnPropertyChanged(nameof(Title)); OnPropertyChanged(nameof(Info)); OnPropertyChanged(nameof(Recoverable)); Changed(); }
}

public static class DuplicateService
{
    [StructLayout(LayoutKind.Sequential)]
    private struct BY_HANDLE_FILE_INFORMATION
    {
        public uint FileAttributes;
        public System.Runtime.InteropServices.ComTypes.FILETIME CreationTime, LastAccessTime, LastWriteTime;
        public uint VolumeSerialNumber, FileSizeHigh, FileSizeLow, NumberOfLinks, FileIndexHigh, FileIndexLow;
    }

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool GetFileInformationByHandle(Microsoft.Win32.SafeHandles.SafeFileHandle h, out BY_HANDLE_FILE_INFORMATION info);

    private static string? FileId(string path)
    {
        try
        {
            using var h = File.OpenHandle(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            return GetFileInformationByHandle(h, out var i) ? i.VolumeSerialNumber + ":" + i.FileIndexHigh + ":" + i.FileIndexLow : null;
        }
        catch { return null; }
    }

    /// <summary>Até este tamanho o arquivo é lido inteiro já na primeira comparação.</summary>
    private const int SmallFile = 128 * 1024;

    private static string HashOf(string path, bool partial, CancellationToken ct)
    {
        using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, 1 << 20, FileOptions.SequentialScan);
        using var h = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        var buf = new byte[1 << 20];
        if (partial && fs.Length > SmallFile)
        {
            const int chunk = SmallFile / 2;
            var n = fs.Read(buf, 0, chunk);
            h.AppendData(buf, 0, n);
            fs.Seek(-chunk, SeekOrigin.End);
            n = fs.Read(buf, 0, chunk);
            h.AppendData(buf, 0, n);
        }
        else
        {
            int n;
            while ((n = fs.Read(buf, 0, buf.Length)) > 0)
            {
                ct.ThrowIfCancellationRequested();
                h.AppendData(buf, 0, n);
            }
        }
        return Convert.ToHexString(h.GetHashAndReset());
    }

    /// <summary>Pastas de projetos de software: as cópias ali são geradas de propósito pela compilação.</summary>
    public static readonly HashSet<string> DevFolders = new(StringComparer.OrdinalIgnoreCase)
    {
        ".git", ".svn", ".hg", "node_modules", "bin", "obj", ".vs", ".idea", "__pycache__", ".venv", "venv", ".gradle", "target", "dist", "build", ".next", ".nuget"
    };

    public static Task<List<DuplicateGroup>> ScanAsync(IReadOnlyList<string> folders, long minBytes, bool skipHidden,
        IProgress<(string Text, double Percent)>? progress, CancellationToken ct, bool skipDevFolders = true) => Task.Run(() =>
    {
        // 1) lista e agrupa por tamanho
        var bySize = new Dictionary<long, List<(string Path, DateTime Mod)>>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        long listed = 0;
        foreach (var folder in folders.Where(Directory.Exists))
        {
            var stack = new Stack<string>();
            stack.Push(folder);
            while (stack.Count > 0)
            {
                ct.ThrowIfCancellationRequested();
                var dir = stack.Pop();
                if (DiskService.IsInWindowsFolder(dir) || ExclusionService.IsExcluded(dir)) continue;
                List<FileSystemInfo> entries;
                try { entries = new DirectoryInfo(dir).EnumerateFileSystemInfos("*", new EnumerationOptions { IgnoreInaccessible = true, AttributesToSkip = 0 }).ToList(); }
                catch { continue; }
                foreach (var e in entries)
                {
                    var a = e.Attributes;
                    if ((a & FileAttributes.ReparsePoint) != 0) continue;
                    if (skipHidden && (a & (FileAttributes.Hidden | FileAttributes.System)) != 0) continue;
                    if (e is DirectoryInfo d)
                    {
                        if (skipDevFolders && DevFolders.Contains(d.Name)) continue;
                        stack.Push(d.FullName);
                        continue;
                    }
                    if (e is not FileInfo f || FileKinds.IsCloudPlaceholder(a)) continue;
                    long len;
                    try { len = f.Length; } catch { continue; }
                    if (len < Math.Max(1, minBytes) || !seen.Add(f.FullName) || ExclusionService.IsExcluded(f.FullName)) continue;
                    if ((++listed & 2047) == 0) progress?.Report((L.T("Listando arquivos… ") + listed.ToString("N0"), -1));
                    if (!bySize.TryGetValue(len, out var l)) bySize[len] = l = [];
                    l.Add((f.FullName, f.LastWriteTime));
                }
            }
        }

        var candidates = bySize.Where(kv => kv.Value.Count > 1).ToList();
        var totalCandidates = candidates.Sum(kv => kv.Value.Count);
        var processed = 0;
        var groups = new List<DuplicateGroup>();

        foreach (var (size, files) in candidates)
        {
            ct.ThrowIfCancellationRequested();
            // hard links apontam para o mesmo arquivo: não são cópias e não liberam espaço
            var unique = new List<(string Path, DateTime Mod)>();
            var ids = new HashSet<string>();
            foreach (var f in files)
            {
                var id = FileId(f.Path);
                if (id is null || ids.Add(id)) unique.Add(f);
            }
            if (unique.Count < 2) { processed += files.Count; continue; }

            // 2) hash parcial (início e fim) e 3) hash completo
            var byPartial = new Dictionary<string, List<(string Path, DateTime Mod)>>();
            foreach (var f in unique)
            {
                processed++;
                if ((processed & 31) == 0) progress?.Report((L.T("Comparando conteúdo… ") + processed.ToString("N0") + L.T(" de ") + totalCandidates.ToString("N0"), processed * 100.0 / totalCandidates));
                try
                {
                    var hp = HashOf(f.Path, partial: true, ct);
                    if (!byPartial.TryGetValue(hp, out var l)) byPartial[hp] = l = [];
                    l.Add(f);
                }
                catch (IOException) { }
                catch (UnauthorizedAccessException) { }
            }
            foreach (var same in byPartial.Values.Where(v => v.Count > 1))
            {
                var byFull = new Dictionary<string, List<(string Path, DateTime Mod)>>();
                foreach (var f in same)
                {
                    try
                    {
                        var hf = size <= SmallFile ? "p" : HashOf(f.Path, partial: false, ct);
                        if (!byFull.TryGetValue(hf, out var l)) byFull[hf] = l = [];
                        l.Add(f);
                    }
                    catch (IOException) { }
                    catch (UnauthorizedAccessException) { }
                }
                foreach (var (hash, list) in byFull.Where(kv => kv.Value.Count > 1))
                {
                    var g = new DuplicateGroup { Size = size, Hash = hash };
                    foreach (var f in list.OrderBy(x => x.Mod)) g.Files.Add(new DuplicateFile { Group = g, Path = f.Path, Modified = f.Mod });
                    groups.Add(g);
                }
            }
        }
        return groups.OrderByDescending(g => g.Recoverable).ToList();
    }, ct);

    /// <summary>O arquivo continua igual ao que foi comparado na busca (existe, com o mesmo tamanho e a mesma data).</summary>
    public static bool Unchanged(DuplicateFile f)
    {
        try
        {
            var info = new FileInfo(f.Path);
            return info.Exists && info.Length == f.Group.Size && info.LastWriteTime == f.Modified;
        }
        catch { return false; }
    }

    /// <summary>Marcados que podem ser apagados sem perder o conteúdo: sempre sobra no disco uma cópia não marcada e inalterada.</summary>
    public static List<DuplicateFile> SafeToDelete(IEnumerable<DuplicateGroup> groups) => groups
        .Where(g => g.Live.Any(f => !f.IsSelected && Unchanged(f)))
        .SelectMany(g => g.Live).Where(f => f.IsSelected && Unchanged(f)).ToList();

    /// <summary>Marca todos menos um arquivo de cada grupo, segundo a regra escolhida.</summary>
    public static void AutoSelect(IEnumerable<DuplicateGroup> groups, string rule)
    {
        foreach (var g in groups)
        {
            var live = g.Live.ToList();
            if (live.Count == 0) continue;
            var keep = rule switch
            {
                "newest" => live.OrderByDescending(f => f.Modified).First(),
                "shortest" => live.OrderBy(f => f.Path.Length).ThenBy(f => f.Modified).First(),
                _ => live.OrderBy(f => f.Modified).First()
            };
            foreach (var f in live) f.IsSelected = !ReferenceEquals(f, keep);
        }
    }
}

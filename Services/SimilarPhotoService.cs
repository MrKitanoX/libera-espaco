using System.Numerics;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using LiberaEspaco.Infrastructure;
using LiberaEspaco.Models;

namespace LiberaEspaco.Services;

/// <summary>Resumo visual de uma foto: 128 comparações de claridade entre vizinhos e a cor média de 16 regiões.</summary>
public sealed record PhotoSignature(ulong Horizontal, ulong Vertical, byte[] Colors, double Aspect)
{
    public int Distance(PhotoSignature o) => BitOperations.PopCount(Horizontal ^ o.Horizontal) + BitOperations.PopCount(Vertical ^ o.Vertical);

    /// <summary>Diferença média de cor, de 0 a 255.</summary>
    public double ColorDistance(PhotoSignature o)
    {
        var sum = 0;
        for (var i = 0; i < Colors.Length; i++) sum += Math.Abs(Colors[i] - o.Colors[i]);
        return sum / (double)Colors.Length;
    }
}

public sealed class PhotoFile : ObservableObject, ICheckable
{
    public PhotoGroup Group { get; internal set; } = null!;
    public string Path { get; init; } = "";
    public long Size { get; init; }
    public DateTime Modified { get; init; }
    public int Width { get; init; }
    public int Height { get; init; }
    internal PhotoSignature Signature { get; init; } = null!;

    public string Name => System.IO.Path.GetFileName(Path);
    public long Pixels => (long)Width * Height;
    public string Detail => Width + " × " + Height + "  •  " + Format.Bytes(Size);
    public string Hint => Path + "\n" + Modified.ToString(L.T("dd/MM/yyyy HH:mm"));

    private bool _isBest;
    /// <summary>A de maior resolução do grupo; em empate, a de arquivo maior.</summary>
    public bool IsBest { get => _isBest; internal set => Set(ref _isBest, value); }

    private bool _isSelected;
    public bool IsSelected { get => _isSelected; set { if (Set(ref _isSelected, value)) Group.Changed(); } }
    public bool Removed { get; set; }

    private ImageSource? _thumb;
    private bool _asked;
    /// <summary>Miniatura, carregada quando a foto aparece na tela.</summary>
    public ImageSource? Thumb
    {
        get
        {
            if (!_asked)
            {
                _asked = true;
                _ = Task.Run(() => { if (SimilarPhotoService.Decode(Path, 220) is { } image) { _thumb = image; OnPropertyChanged(nameof(Thumb)); } });
            }
            return _thumb;
        }
    }
}

public sealed class PhotoGroup : ObservableObject
{
    public PhotoGroup(IEnumerable<PhotoFile> files)
    {
        foreach (var f in files.OrderByDescending(f => f.Pixels).ThenByDescending(f => f.Size).ThenBy(f => f.Modified)) { f.Group = this; Files.Add(f); }
        MarkBest();
    }

    public System.Collections.ObjectModel.ObservableCollection<PhotoFile> Files { get; } = [];
    public event Action? SelectionChanged;

    public string Title => L.P(Files.Count, "{0} foto parecida", "{0} fotos parecidas");
    /// <summary>O que sairia do disco ficando só a melhor.</summary>
    public long Recoverable => Files.Sum(f => f.Size) - (Files.Count > 0 ? Files[0].Size : 0);
    public string Info => L.F("até {0} a liberar", Format.Bytes(Recoverable));
    public DateTime Newest => Files.Count == 0 ? default : Files.Max(f => f.Modified);
    public string FirstName => Files.Count == 0 ? "" : Files[0].Name;
    public bool AllSelected => Files.Count > 0 && Files.All(f => f.IsSelected);
    public string Warning => AllSelected ? L.T("Todas estão marcadas: este grupo será ignorado para não perder a foto.") : "";

    internal void Changed()
    {
        OnPropertyChanged(nameof(Warning));
        SelectionChanged?.Invoke();
    }

    internal void MarkBest() { for (var i = 0; i < Files.Count; i++) Files[i].IsBest = i == 0; }

    internal void Refresh()
    {
        MarkBest();
        foreach (var n in new[] { nameof(Title), nameof(Info), nameof(Warning) }) OnPropertyChanged(n);
    }
}

/// <summary>Acha fotos que mostram a mesma cena: redimensionadas, recomprimidas ou tiradas em sequência. Só lê os arquivos.</summary>
public static class SimilarPhotoService
{
    private static readonly HashSet<string> Extensions = new(StringComparer.OrdinalIgnoreCase) { ".jpg", ".jpeg", ".png", ".bmp", ".webp", ".heic", ".tif", ".tiff" };
    /// <summary>Ícones e enfeites de sites são pequenos e parecidos entre si sem serem fotos repetidas.</summary>
    private const long MinFile = 5 << 10;
    private const int MinSide = 200;

    /// <summary>Limites: diferenças entre os 128 pontos e na cor média.</summary>
    public static (int Bits, double Color) Limits(bool strict) => strict ? (8, 8) : (20, 16);

    public static bool Similar(PhotoSignature a, PhotoSignature b, bool strict)
    {
        var (bits, color) = Limits(strict);
        return Math.Abs(a.Aspect - b.Aspect) <= 0.03 * Math.Max(a.Aspect, b.Aspect) && a.Distance(b) <= bits && a.ColorDistance(b) <= color;
    }

    public static Task<List<PhotoGroup>> ScanAsync(IReadOnlyList<string> folders, bool strict, IProgress<(string Text, double Percent)>? progress, CancellationToken ct) => Task.Run(() =>
    {
        var paths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var options = new EnumerationOptions { RecurseSubdirectories = true, IgnoreInaccessible = true, AttributesToSkip = FileAttributes.Hidden | FileAttributes.System | FileAttributes.ReparsePoint };
        foreach (var folder in folders.Where(Directory.Exists))
            foreach (var f in new DirectoryInfo(folder).EnumerateFiles("*", options))
            {
                ct.ThrowIfCancellationRequested();
                if (!Extensions.Contains(f.Extension) || f.Length < MinFile || FileKinds.IsCloudPlaceholder(f.Attributes) || ExclusionService.IsExcluded(f.FullName)) continue;
                if (f.FullName[folder.Length..].Split('\\').SkipLast(1).Any(DuplicateService.DevFolders.Contains)) continue;
                paths.Add(f.FullName);
            }

        var photos = new System.Collections.Concurrent.ConcurrentBag<PhotoFile>();
        var done = 0;
        Parallel.ForEach(paths, new ParallelOptions { MaxDegreeOfParallelism = Math.Clamp(Environment.ProcessorCount / 2, 1, 6), CancellationToken = ct }, path =>
        {
            if (Read(path) is { } photo) photos.Add(photo);
            var n = Interlocked.Increment(ref done);
            if (n % 20 == 0) progress?.Report((L.F("Olhando {0} de {1} fotos…", n, paths.Count), 100.0 * n / paths.Count));
        });
        ct.ThrowIfCancellationRequested();
        return Group(photos.OrderBy(p => p.Path, StringComparer.OrdinalIgnoreCase).ToList(), strict, ct);
    }, ct);

    /// <summary>Cada foto do grupo é parecida com todas as outras: numa sequência longa, a primeira e a última podem já não ter nada a ver.</summary>
    internal static List<PhotoGroup> Group(IReadOnlyList<PhotoFile> photos, bool strict, CancellationToken ct)
    {
        var groups = new List<List<PhotoFile>>();
        var used = new bool[photos.Count];
        for (var i = 0; i < photos.Count; i++)
        {
            ct.ThrowIfCancellationRequested();
            if (used[i]) continue;
            List<PhotoFile> group = [photos[i]];
            for (var j = i + 1; j < photos.Count; j++)
            {
                if (used[j] || !Similar(photos[i].Signature, photos[j].Signature, strict) || !group.All(g => Similar(g.Signature, photos[j].Signature, strict))) continue;
                group.Add(photos[j]);
                used[j] = true;
            }
            if (group.Count > 1) groups.Add(group);
        }
        return groups.Select(g => new PhotoGroup(g)).OrderByDescending(g => g.Recoverable).ToList();
    }

    internal static PhotoFile? Read(string path)
    {
        try
        {
            var info = new FileInfo(path);
            int width, height;
            using (var s = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
            {
                var frame = BitmapDecoder.Create(s, BitmapCreateOptions.DelayCreation | BitmapCreateOptions.IgnoreColorProfile, BitmapCacheOption.None).Frames[0];
                (width, height) = (frame.PixelWidth, frame.PixelHeight);
            }
            if (width < MinSide || height < MinSide) return null;
            return Decode(path, 144) is { } small && Sign(small) is { } signature
                ? new PhotoFile { Path = path, Size = info.Length, Modified = info.LastWriteTime, Width = width, Height = height, Signature = signature } : null;
        }
        catch (Exception ex) when (IsBadImage(ex)) { return null; }
    }

    /// <summary>Arquivo corrompido, formato sem leitor instalado (HEIC) ou preso por outro programa.</summary>
    private static bool IsBadImage(Exception ex) => ex is IOException or UnauthorizedAccessException or NotSupportedException or System.Runtime.InteropServices.COMException
        or ArgumentException or InvalidOperationException or OverflowException or OutOfMemoryException;

    internal static BitmapSource? Decode(string path, int width)
    {
        try
        {
            using var s = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            var b = new BitmapImage();
            b.BeginInit();
            b.CacheOption = BitmapCacheOption.OnLoad;
            b.CreateOptions = BitmapCreateOptions.IgnoreColorProfile;
            b.DecodePixelWidth = width;
            b.StreamSource = s;
            b.EndInit();
            b.Freeze();
            return b;
        }
        catch (Exception ex) when (IsBadImage(ex)) { return null; }
    }

    /// <summary>Null em imagem quase lisa (página em branco, tela de uma cor só): não há o que comparar.</summary>
    internal static PhotoSignature? Sign(BitmapSource image)
    {
        var source = new FormatConvertedBitmap(image, PixelFormats.Bgr32, null, 0);
        int w = source.PixelWidth, h = source.PixelHeight, stride = w * 4;
        if (w < 9 || h < 9) return null;
        var px = new byte[stride * h];
        source.CopyPixels(px, stride, 0);

        double Channel(int column, int row, int columns, int rows, int channel) // média da região; canal -1 = claridade
        {
            int x0 = column * w / columns, x1 = Math.Max(x0 + 1, (column + 1) * w / columns), y0 = row * h / rows, y1 = Math.Max(y0 + 1, (row + 1) * h / rows);
            double sum = 0;
            for (var y = y0; y < y1; y++)
                for (var x = x0; x < x1; x++)
                {
                    var p = y * stride + x * 4;
                    sum += channel >= 0 ? px[p + channel] : 0.114 * px[p] + 0.587 * px[p + 1] + 0.299 * px[p + 2];
                }
            return sum / ((x1 - x0) * (y1 - y0));
        }

        ulong horizontal = 0, vertical = 0;
        double min = 255, max = 0;
        for (var a = 0; a < 8; a++)
            for (var b = 0; b < 8; b++)
            {
                double left = Channel(b, a, 9, 8, -1), right = Channel(b + 1, a, 9, 8, -1);
                if (left < right) horizontal |= 1UL << (a * 8 + b);
                if (Channel(a, b, 8, 9, -1) < Channel(a, b + 1, 8, 9, -1)) vertical |= 1UL << (a * 8 + b);
                min = Math.Min(min, left);
                max = Math.Max(max, left);
            }
        if (max - min < 12) return null;
        var colors = new byte[48];
        for (var i = 0; i < 48; i++) colors[i] = (byte)Channel(i / 3 % 4, i / 12, 4, 4, i % 3);
        return new(horizontal, vertical, colors, w / (double)h);
    }

    public static bool Unchanged(PhotoFile f)
    {
        try
        {
            var info = new FileInfo(f.Path);
            return info.Exists && info.Length == f.Size && info.LastWriteTime == f.Modified;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return false; }
    }

    /// <summary>Marcadas que podem ir para a Lixeira: em cada grupo sempre sobra uma foto não marcada e que ainda existe.</summary>
    public static List<PhotoFile> SafeToDelete(IEnumerable<PhotoGroup> groups) => groups
        .Where(g => g.Files.Any(f => !f.IsSelected && Unchanged(f)))
        .SelectMany(g => g.Files).Where(f => f.IsSelected && Unchanged(f)).ToList();
}

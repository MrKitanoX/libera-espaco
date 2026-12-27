using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using LiberaEspaco.Models;
using LiberaEspaco.Native;

namespace LiberaEspaco.Services;

public enum DiskBenchmarkStage { Prepare, SequentialRead, SequentialWrite, RandomRead, RandomWrite }

/// <summary>Resultado de uma etapa. MB/s usa 1 MB = 1.000.000 bytes, como os fabricantes.</summary>
public sealed record DiskMeasure(double MBps, double Iops)
{
    public static DiskMeasure? From(long bytes, TimeSpan elapsed, int block)
        => bytes <= 0 || elapsed <= TimeSpan.Zero ? null : new(bytes / 1e6 / elapsed.TotalSeconds, bytes / (double)block / elapsed.TotalSeconds);
}

public sealed record DiskBenchmarkResult
{
    /// <summary>Raiz da unidade, ex.: C:\</summary>
    public string Root { get; init; } = "";
    /// <summary>Número de série do volume: a letra pode passar para outra unidade.</summary>
    public uint VolumeSerial { get; init; }
    public DateTime Date { get; init; }
    public int FileMB { get; init; }
    public DiskMeasure? SequentialRead { get; init; }
    public DiskMeasure? SequentialWrite { get; init; }
    public DiskMeasure? RandomRead { get; init; }
    public DiskMeasure? RandomWrite { get; init; }
}

public sealed record DiskBenchmarkProgress(DiskBenchmarkStage Stage, double Percent, DiskBenchmarkResult Partial);

/// <summary>Unidade que pode aparecer na lista do teste.</summary>
public sealed record DiskBenchmarkDrive(string Root, string Label, DriveType Type, bool Ready, bool ReadOnly, long Free, uint Serial)
{
    public string Text => (Label.Length > 0 ? Label : Type == DriveType.Removable ? L.T("Unidade removível") : L.T("Disco local")) + " (" + Root.TrimEnd('\\') + ")";
}

/// <summary>Erro esperado, com mensagem já traduzida para mostrar ao usuário.</summary>
public sealed class DiskBenchmarkException(string message, Exception? inner = null) : Exception(message, inner);

/// <summary>
/// Teste de velocidade de uma unidade com um arquivo temporário próprio, sem o cache do Windows.
/// Sequencial: blocos de 1 MB com 8 pedidos na fila. Aleatório: 4 KB, um pedido por vez, como no uso comum.
/// </summary>
public static class DiskBenchmarkService
{
    public const string FolderName = "LiberaEspaco.TesteDeVelocidade";
    public const string FileName = "liberaespaco-velocidade.tmp";
    public const int DefaultMB = 512, MinMB = 64, MaxMB = 1024;
    public const int SequentialBlock = 1 << 20, RandomBlock = 4096, SequentialQueue = 8, RandomQueue = 1;
    /// <summary>Espaço que precisa sobrar livre depois de criar o arquivo.</summary>
    public const long FreeMargin = 1L << 30;
    /// <summary>Preparo, duas passadas em sequência e até uma em acesso aleatório.</summary>
    public const int MaxWrittenFactor = 4;

    private const int PrepareBlock = 8 << 20;
    private static readonly SemaphoreSlim Gate = new(1, 1);

    /// <summary>Limite de cada etapa. A soma dá 26 s; o resto até 30 s é folga para esvaziar a fila.</summary>
    public static TimeSpan Limit(DiskBenchmarkStage stage) => TimeSpan.FromSeconds(stage switch
    {
        DiskBenchmarkStage.Prepare => 8,
        DiskBenchmarkStage.SequentialRead or DiskBenchmarkStage.SequentialWrite => 5,
        _ => 4
    });

    /// <summary>Porcentagem do teste inteiro a partir da fração (0..1) da etapa atual.</summary>
    public static double Overall(DiskBenchmarkStage stage, double fraction)
    {
        double before = 0, total = 0;
        foreach (var s in Enum.GetValues<DiskBenchmarkStage>())
        {
            var seconds = Limit(s).TotalSeconds;
            total += seconds;
            if (s < stage) before += seconds;
        }
        return 100 * (before + Limit(stage).TotalSeconds * Math.Clamp(fraction, 0, 1)) / total;
    }

    // ------------------------------------------------------------ unidades

    /// <summary>Discos fixos e removíveis prontos. Pode demorar em unidade adormecida: chame fora da interface.</summary>
    public static List<DiskBenchmarkDrive> ListDrives()
        => DriveInfo.GetDrives().Where(d => d.DriveType is DriveType.Fixed or DriveType.Removable).Select(Describe).Where(d => d.Ready).ToList();

    public static DiskBenchmarkDrive Describe(DriveInfo d)
    {
        var root = d.RootDirectory.FullName;
        var type = d.DriveType;
        try
        {
            if (type is DriveType.Network or DriveType.NoRootDirectory || !d.IsReady) return new(root, "", type, false, false, 0, 0);
            var known = GetVolumeInformationW(root, IntPtr.Zero, 0, out var serial, out _, out var flags, IntPtr.Zero, 0);
            return new(root, d.VolumeLabel, type, true, known && (flags & 0x00080000) != 0, d.AvailableFreeSpace, known ? serial : 0);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return new(root, "", type, false, false, 0, 0); }
    }

    /// <summary>"d", "D:" ou "D:\" viram "D:\". Outra coisa vira null.</summary>
    public static string? NormalizeRoot(string? text)
    {
        var t = (text ?? "").Trim();
        return t.Length is >= 1 and <= 3 && char.IsAsciiLetter(t[0]) && ":\\".StartsWith(t[1..], StringComparison.Ordinal) ? char.ToUpperInvariant(t[0]) + ":\\" : null;
    }

    /// <summary>Motivo para não testar a unidade, ou null se dá para testar.</summary>
    public static string? Blocker(DiskBenchmarkDrive d, int fileMB)
    {
        if (d.Type == DriveType.Network) return L.T("Unidades de rede não podem ser testadas: o resultado mediria a rede.");
        if (d.Type is not (DriveType.Fixed or DriveType.Removable)) return L.T("Este tipo de unidade não pode ser testado.");
        if (!d.Ready) return L.T("A unidade não está pronta.");
        if (d.ReadOnly) return L.T("A unidade é somente leitura.");
        var need = ((long)fileMB << 20) + FreeMargin;
        return d.Free < need ? L.F("Espaço livre insuficiente: o teste precisa de {0} e há {1}.", Format.Bytes(need), Format.Bytes(d.Free)) : null;
    }

    // ------------------------------------------------------------ teste

    public static Task<DiskBenchmarkResult> RunAsync(string root, int fileMB, IProgress<DiskBenchmarkProgress>? progress, CancellationToken ct)
        => Task.Factory.StartNew(() => Run(root, fileMB, progress, ct), CancellationToken.None, TaskCreationOptions.LongRunning, TaskScheduler.Default);

    private static DiskBenchmarkResult Run(string rootText, int fileMB, IProgress<DiskBenchmarkProgress>? progress, CancellationToken ct)
    {
        var root = NormalizeRoot(rootText) ?? throw new DiskBenchmarkException(L.T("Unidade inválida."));
        fileMB = Math.Clamp(fileMB, MinMB, MaxMB);
        if (!Gate.Wait(0)) throw new DiskBenchmarkException(L.T("Já existe um teste em andamento."));
        try
        {
            CleanLeftovers(root);
            var drive = Describe(new DriveInfo(root));
            if (Blocker(drive, fileMB) is { } reason) throw new DiskBenchmarkException(reason);
            Log.Info("Velocidade do disco: teste em " + root + " com " + fileMB + " MB");
            var result = Measure(drive, fileMB, progress, ct);
            Log.Info("Velocidade do disco: " + root + " " + Describe(result));
            return result;
        }
        catch (Win32Exception ex) { throw new DiskBenchmarkException(ErrorText(ex.NativeErrorCode, ex.Message), ex); }
        catch (UnauthorizedAccessException ex) { throw new DiskBenchmarkException(ErrorText(5, ex.Message), ex); }
        catch (DiskStalledException ex) { throw new DiskBenchmarkException(L.T("A unidade parou de responder durante o teste."), ex); }
        catch (IOException ex) { throw new DiskBenchmarkException(ErrorText(ex.HResult & 0xFFFF, ex.Message), ex); }
        finally
        {
            CleanLeftovers(root);
            Gate.Release();
        }
    }

    private static DiskBenchmarkResult Measure(DiskBenchmarkDrive drive, int fileMB, IProgress<DiskBenchmarkProgress>? progress, CancellationToken ct)
    {
        if (GetDiskFreeSpaceW(drive.Root, out _, out var sector, out _, out _) && sector > RandomBlock)
            throw new DiskBenchmarkException(L.T("O tamanho de setor desta unidade não é compatível com o teste."));

        var folder = Path.Combine(drive.Root, FolderName);
        var info = Directory.CreateDirectory(folder);
        if ((info.Attributes & FileAttributes.ReparsePoint) != 0) throw new DiskBenchmarkException(L.F("A pasta {0} é um atalho para outro lugar. Remova-a e tente de novo.", folder));

        var size = (long)fileMB << 20;
        var result = new DiskBenchmarkResult { Root = drive.Root, VolumeSerial = drive.Serial };
        using var file = OverlappedFile.Create(Path.Combine(folder, FileName), size);

        (long Bytes, TimeSpan Elapsed) Step(DiskBenchmarkStage stage, bool write, int block, int queue, long maxBytes, Func<long, long> offsetOf)
        {
            var partial = result;
            progress?.Report(new(stage, Overall(stage, 0), partial));
            return file.Run(write, block, queue, maxBytes, Limit(stage), offsetOf, f => progress?.Report(new(stage, Overall(stage, f), partial)), ct);
        }

        // Preenche o arquivo antes de medir: gravar além do que já foi escrito é sempre síncrono no NTFS, e ler
        // trecho nunca gravado nem chega ao disco. Em unidade lenta, o teste usa só a parte que deu tempo de preencher.
        var filled = Step(DiskBenchmarkStage.Prepare, true, PrepareBlock, 1, size, i => i * PrepareBlock).Bytes;
        if (filled < PrepareBlock) throw new DiskBenchmarkException(L.T("A unidade é lenta demais para concluir o teste."));
        result = result with { FileMB = (int)(filled >> 20) };
        long seqBlocks = filled / SequentialBlock, randomBlocks = filled / RandomBlock;

        var m = Step(DiskBenchmarkStage.SequentialRead, false, SequentialBlock, SequentialQueue, filled * 8, i => i % seqBlocks * SequentialBlock);
        result = result with { SequentialRead = DiskMeasure.From(m.Bytes, m.Elapsed, SequentialBlock) };
        m = Step(DiskBenchmarkStage.SequentialWrite, true, SequentialBlock, SequentialQueue, filled * 2, i => i % seqBlocks * SequentialBlock);
        result = result with { SequentialWrite = DiskMeasure.From(m.Bytes, m.Elapsed, SequentialBlock) };
        m = Step(DiskBenchmarkStage.RandomRead, false, RandomBlock, RandomQueue, filled, _ => Random.Shared.NextInt64(randomBlocks) * RandomBlock);
        result = result with { RandomRead = DiskMeasure.From(m.Bytes, m.Elapsed, RandomBlock) };
        m = Step(DiskBenchmarkStage.RandomWrite, true, RandomBlock, RandomQueue, filled, _ => Random.Shared.NextInt64(randomBlocks) * RandomBlock);
        result = result with { RandomWrite = DiskMeasure.From(m.Bytes, m.Elapsed, RandomBlock), Date = DateTime.Now };
        progress?.Report(new(DiskBenchmarkStage.RandomWrite, 100, result));
        return result;
    }

    /// <summary>
    /// Apaga só o arquivo com o nome exato do teste e, se ficar vazia, a pasta dele. O sistema já apaga o arquivo ao fechar;
    /// isto cobre queda de energia. Se outro teste estiver usando o arquivo, ele não é tocado.
    /// </summary>
    public static bool CleanLeftovers(string root)
    {
        var folder = Path.Combine(root, FolderName);
        try
        {
            var info = new DirectoryInfo(folder);
            if (!info.Exists || (info.Attributes & FileAttributes.ReparsePoint) != 0) return !info.Exists;
            File.Delete(Path.Combine(folder, FileName));
            if (!info.EnumerateFileSystemInfos().Any()) info.Delete();
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Log.Warn("Velocidade do disco: não foi possível limpar " + folder + ": " + ex.Message);
            return false;
        }
    }

    public static string ErrorText(int code, string systemMessage) => code switch
    {
        5 => L.T("Sem permissão para gravar nesta unidade. Abra o LiberaEspaço como administrador."),
        19 => L.T("A unidade está protegida contra gravação."),
        32 or 80 or 183 => L.T("Outro teste está usando esta unidade."),
        39 or 112 => L.T("O espaço da unidade acabou durante o teste."),
        21 or 31 or 55 or 433 or 1006 or 1117 or 1167 => L.T("A unidade foi desconectada ou parou de responder."),
        _ => L.F("O teste falhou: {0}", systemMessage)
    };

    // ------------------------------------------------------------ leitura do resultado

    /// <summary>Compara com faixas típicas. Diz com o que o resultado se parece, sem afirmar qual é a unidade.</summary>
    public static string Interpret(DiskBenchmarkResult r)
    {
        if (r.SequentialRead is not { } seq || r.RandomRead is not { } random) return "";
        if (random.Iops < 1000)
            return seq.MBps < 350
                ? L.T("Resultado típico de HD ou pendrive. Um SSD deixaria o Windows e os programas bem mais rápidos.")
                : L.T("Bom para arquivos grandes, mas lento para muitos arquivos pequenos.");
        if (seq.MBps < 200) return L.T("Ágil com arquivos pequenos, mas lento com os grandes. É comum em cartões e portas USB 2.0.");
        if (seq.MBps < 700) return L.T("Resultado típico de SSD SATA. Bom para Windows, programas e jogos.");
        return seq.MBps < 2500
            ? L.T("Acima de um SSD SATA, na faixa de um NVMe de entrada ou SSD USB rápido.")
            : L.T("Resultado típico de SSD NVMe. Ótimo para qualquer uso.");
    }

    public static string SpeedText(DiskMeasure? m) => m is null ? L.T("não informado") : m.MBps.ToString(m.MBps >= 100 ? "N0" : "N1") + " MB/s";
    public static string IopsText(DiskMeasure? m) => m is null ? "" : m.Iops.ToString(m.Iops >= 10 ? "N0" : "N1") + " IOPS";

    public static string Describe(DiskBenchmarkResult r)
        => "leitura " + SpeedText(r.SequentialRead) + ", gravação " + SpeedText(r.SequentialWrite)
           + ", leitura 4K " + SpeedText(r.RandomRead) + " (" + IopsText(r.RandomRead) + "), gravação 4K " + SpeedText(r.RandomWrite) + " (" + IopsText(r.RandomWrite) + ")";

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool GetVolumeInformationW(string root, IntPtr name, uint nameSize, out uint serial, out uint maxComponent, out uint flags, IntPtr fs, uint fsSize);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool GetDiskFreeSpaceW(string root, out uint sectorsPerCluster, out uint bytesPerSector, out uint freeClusters, out uint totalClusters);
}

/// <summary>Último resultado de cada unidade, em disk-benchmark.json.</summary>
public static class DiskBenchmarkStore
{
    private static readonly object Gate = new();
    private static readonly JsonSerializerOptions Options = new() { WriteIndented = true, PropertyNamingPolicy = JsonNamingPolicy.CamelCase };
    public static string DefaultPath => Path.Combine(Log.DataRoot, "disk-benchmark.json");

    public static List<DiskBenchmarkResult> Load(string? path = null)
    {
        path ??= DefaultPath;
        lock (Gate)
        {
            try
            {
                if (!File.Exists(path)) return [];
                return (JsonSerializer.Deserialize<List<DiskBenchmarkResult?>>(File.ReadAllText(path), Options) ?? []).OfType<DiskBenchmarkResult>().ToList();
            }
            catch (Exception ex) when (ex is JsonException or IOException or UnauthorizedAccessException)
            {
                Log.Warn("Velocidade do disco: histórico ilegível: " + ex.Message);
                return [];
            }
        }
    }

    public static DiskBenchmarkResult? Find(IEnumerable<DiskBenchmarkResult> all, DiskBenchmarkDrive drive)
        => all.FirstOrDefault(r => Same(r, drive.Root, drive.Serial));

    public static void Save(DiskBenchmarkResult result, string? path = null)
    {
        path ??= DefaultPath;
        lock (Gate)
        {
            try
            {
                var all = Load(path).Where(r => !Same(r, result.Root, result.VolumeSerial)).Append(result).ToList();
                Directory.CreateDirectory(Path.GetDirectoryName(path)!);
                File.WriteAllText(path + ".tmp", JsonSerializer.Serialize(all, Options), Encoding.UTF8);
                File.Move(path + ".tmp", path, true);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { Log.Error("Velocidade do disco: falha ao salvar o resultado", ex); }
        }
    }

    // sem número de série (volume que não informa), vale a letra
    private static bool Same(DiskBenchmarkResult r, string root, uint serial)
        => r.VolumeSerial == serial && (serial != 0 || string.Equals(r.Root, root, StringComparison.OrdinalIgnoreCase));
}

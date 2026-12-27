using System.Text;
using LiberaEspaco.Models;
using LiberaEspaco.Native;

namespace LiberaEspaco.Services;

/// <summary>Lê a saúde dos discos físicos. Só leitura; sem administrador vem menos informação.</summary>
public static class DiskHealthService
{
    private const int MaxDisks = 64;
    private static readonly TimeSpan DiskTimeout = TimeSpan.FromSeconds(12);
    private static readonly TimeSpan CacheTime = TimeSpan.FromMinutes(5);
    private static (DateTime When, IReadOnlyList<DiskHealth> Disks)? _last;

    public static bool IsElevated => ViewModels.MainViewModel.IsElevated;

    /// <summary>Discos em Atenção ou Crítico, com o motivo principal. Reaproveita uma leitura recente e nunca lança erro.</summary>
    public static async Task<IReadOnlyList<DiskAlert>> GetAlertsAsync()
    {
        try
        {
            var disks = _last is { } l && DateTime.UtcNow - l.When < CacheTime ? l.Disks : await ReadAsync();
            return disks.Where(d => d.State is DiskState.Attention or DiskState.Critical).OrderByDescending(d => d.State)
                .Select(d => new DiskAlert(d.Model, d.Reasons[0], d.State)).ToList();
        }
        catch (Exception ex)
        {
            Log.Warn("Saúde dos discos: " + ex.Message);
            return [];
        }
    }

    public static async Task<IReadOnlyList<DiskHealth>> ReadAsync(CancellationToken ct = default)
    {
        var windowsTask = Task.Run(ReadWindows, CancellationToken.None);
        var letters = await Task.Run(ReadLetters, ct).WaitAsync(DiskTimeout, ct);
        // um disco travado não pode segurar os outros
        var disks = await Task.WhenAll(Enumerable.Range(0, MaxDisks).Select(async i =>
        {
            try { return await Task.Run(() => ReadDisk(i, letters), ct).WaitAsync(DiskTimeout, ct); }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                Log.Warn("Saúde dos discos: disco " + i + ": " + ex.Message);
                return new DiskHealth { Number = i, Letters = LettersOf(letters, i) };
            }
        }));
        var windows = await windowsTask.WaitAsync(ct);
        var list = disks.OfType<DiskHealth>().ToList();
        foreach (var d in list)
        {
            d.Windows = windows.FirstOrDefault(w => w.Number == d.Number);
            DiskHealthRules.Apply(d);
            if (d.Model.Length == 0) d.Model = L.F("Disco {0}", d.Number);
        }
        _last = (DateTime.UtcNow, list);
        await Task.Run(() => DiskHistoryService.Record(list, DateOnly.FromDateTime(DateTime.Now)), CancellationToken.None);
        return list;
    }

    private static List<char> LettersOf(Dictionary<char, IReadOnlyList<int>> letters, int number)
        => letters.Where(l => l.Value.Contains(number)).Select(l => l.Key).Order().ToList();

    private static Dictionary<char, IReadOnlyList<int>> ReadLetters()
    {
        var map = new Dictionary<char, IReadOnlyList<int>>();
        foreach (var drive in DriveInfo.GetDrives().Where(d => d.DriveType is DriveType.Fixed or DriveType.Removable))
            map[drive.Name[0]] = DiskParsing.ParseExtents(StorageNative.VolumeExtents(drive.Name[0], out _));
        return map;
    }

    private static DiskHealth? ReadDisk(int number, Dictionary<char, IReadOnlyList<int>> letters)
    {
        using var h = StorageNative.OpenDisk(number, false, out _);
        if (h is null) return null;
        var descriptor = DiskParsing.ParseDescriptor(StorageNative.DeviceDescriptor(h, out var e1));
        var (size, sector) = DiskParsing.ParseGeometry(StorageNative.Geometry(h, out var e2));
        if (size <= 0 && descriptor?.Removable != false) return null;      // leitor de cartão vazio
        var bus = descriptor?.BusType ?? 0;
        var d = new DiskHealth
        {
            Number = number, Model = descriptor?.Model ?? "", Firmware = descriptor?.Firmware ?? "", BusType = bus, Size = size, SectorSize = sector,
            Kind = DiskHealthRules.KindOf(bus, DiskParsing.ParseSeekPenalty(StorageNative.SeekPenalty(h, out var e3))), Letters = LettersOf(letters, number)
        };
        Note("descritor", e1); Note("geometria", e2); Note("busca", e3);
        if (d.Kind is DiskKind.Usb or DiskKind.Virtual) return d;

        d.TemperatureInfo = DiskParsing.ParseTemperature(StorageNative.Temperature(h, out var e4));
        Note("temperatura", e4);
        var predict = DiskParsing.ParsePredictFailure(StorageNative.PredictFailure(h, out var e5));
        d.FailurePredicted = predict?.Failing;
        Note("previsão de falha", e5);

        const int busRaid = 8;
        if (bus is 0x11 or busRaid)
        {
            d.Nvme = DiskParsing.ParseNvmeDescriptor(StorageNative.NvmeHealth(h, out var e6));
            Note("log NVMe", e6);
            if (d.Nvme is not null) d.Kind = DiskKind.Nvme;
        }
        if (d.Nvme is null && bus != 0x11) ReadAta(d, predict?.Data);
        return d;

        void Note(string what, int error) => d.Trace.Add(what + ": " + StorageNative.ErrorText(error));
    }

    private static void ReadAta(DiskHealth d, byte[]? predictData)
    {
        using var h = StorageNative.OpenDisk(d.Number, true, out var open);
        d.Trace.Add("abrir para SMART: " + StorageNative.ErrorText(open));
        if (h is null)
        {
            // a previsão de falha já traz o setor SMART nos discos ATA
            d.Smart = DiskParsing.ParseSmart(predictData, null);
            return;
        }
        var data = StorageNative.SmartAttributes(h, out var e1);
        var thresholds = StorageNative.SmartThresholds(h, out var e2);
        d.Trace.Add("SMART atributos: " + StorageNative.ErrorText(e1));
        d.Trace.Add("SMART limites: " + StorageNative.ErrorText(e2));
        d.Smart = DiskParsing.ParseSmart(data ?? predictData, thresholds);

        const byte statisticsLog = 4;
        var sectors = DiskParsing.SmartLogSectors(StorageNative.SmartLog(h, 0, 1, out var e3), statisticsLog);
        d.Trace.Add("SMART diretório de logs: " + StorageNative.ErrorText(e3) + ", estatísticas: " + sectors + " setores");
        if (sectors <= 0) return;
        d.Statistics = DiskParsing.ParseStatistics(StorageNative.SmartLog(h, statisticsLog, (byte)Math.Min(sectors, 8), out var e4));
        d.Trace.Add("SMART estatísticas: " + StorageNative.ErrorText(e4));
    }

    // ---------------------------------------------------------------- PowerShell

    // nomes de propriedade e números não mudam com o idioma do Windows; o contador exige administrador
    private const string Script = """
        $ProgressPreference='SilentlyContinue'; $ErrorActionPreference='SilentlyContinue'
        [Console]::OutputEncoding=[Text.Encoding]::UTF8
        $ns='root/Microsoft/Windows/Storage'
        $r=@(Get-CimInstance -Namespace $ns -ClassName MSFT_PhysicalDisk | ForEach-Object {
          $c=$_ | Get-CimAssociatedInstance -ResultClassName MSFT_StorageReliabilityCounter
          $n=0; if([int]::TryParse($_.DeviceId,[ref]$n)){
          [pscustomobject]@{n=$n;model=$_.FriendlyName;fw=$_.FirmwareVersion;health=$_.HealthStatus;op=@($_.OperationalStatus);
            wear=$c.Wear;temp=$c.Temperature;hours=$c.PowerOnHours;uncorrected=$c.ReadErrorsUncorrected}}})
        ConvertTo-Json -InputObject $r -Depth 3 -Compress
        """;

    private static IReadOnlyList<WindowsDiskInfo> ReadWindows()
    {
        var exe = Path.Combine(Environment.SystemDirectory, @"WindowsPowerShell\v1.0\powershell.exe");
        var (code, output) = ProcessUtil.Run(exe, "-NoProfile -NonInteractive -EncodedCommand " + Convert.ToBase64String(Encoding.Unicode.GetBytes(Script)), 20000);
        var list = DiskParsing.ParseWindowsDisks(output);
        if (list.Count == 0) Log.Warn("Saúde dos discos: o Windows não respondeu (código " + code + ")");
        return list;
    }

    // ---------------------------------------------------------------- textos

    public static string KindText(DiskKind kind) => kind switch
    {
        DiskKind.Nvme => "NVMe",
        DiskKind.SataSsd => "SSD SATA",
        DiskKind.HardDisk => L.T("HD"),
        DiskKind.Usb => "USB",
        DiskKind.Virtual => L.T("Virtual"),
        _ => L.T("Tipo não informado")
    };

    public static string StateText(DiskState state) => state switch
    {
        DiskState.Healthy => L.T("Saudável"),
        DiskState.Attention => L.T("Atenção"),
        DiskState.Critical => L.T("Crítico"),
        _ => L.T("Não informado")
    };

    public static string NotReported => L.T("Não informado");
    public static string SizeText(long bytes) => bytes > 0 ? Format.Bytes(bytes) : NotReported;
    public static string LettersText(DiskHealth d) => string.Join(" ", d.Letters.Select(c => c + ":"));

    /// <summary>Linhas (nome, valor) do disco, usadas na página e no relatório. Só entra o que faz sentido para o tipo.</summary>
    public static IReadOnlyList<KeyValuePair<string, string>> MainRows(DiskHealth d) =>
    [
        new(L.T("Vida útil restante"), d.LifeLeft is { } l ? l + "%" : NotReported),
        new(L.T("Temperatura"), d.Temperature is { } t ? t + " °C" : NotReported),
        new(L.T("Tempo ligado"), d.PowerOnHours is { } h ? L.P(h, "{0:N0} hora", "{0:N0} horas") : NotReported),
        new(L.T("Total gravado"), d.BytesWritten is { } w ? Format.Bytes(w) : NotReported)
    ];

    public static IReadOnlyList<KeyValuePair<string, string>> DetailRows(DiskHealth d)
    {
        var rows = new List<KeyValuePair<string, string>>
        {
            new(L.T("Firmware"), d.Firmware.Length > 0 ? d.Firmware : NotReported),
            new(L.T("Total lido"), d.BytesRead is { } r ? Format.Bytes(r) : NotReported),
            Count(L.T("Ciclos de energia"), d.PowerCycles),
            Count(L.T("Desligamentos inesperados"), d.UnsafeShutdowns),
            Count(L.T("Erros de mídia"), d.MediaErrors)
        };
        if (d.Nvme is { } n) rows.Add(new(L.T("Reserva de blocos"), n.AvailableSpare + "%"));
        if (d.Kind is DiskKind.SataSsd or DiskKind.HardDisk)
        {
            rows.Add(Count(L.T("Setores realocados"), d.Reallocated));
            rows.Add(Count(L.T("Setores pendentes"), d.Pending));
        }
        return rows;

        static KeyValuePair<string, string> Count(string name, long? v) => new(name, v?.ToString("N0") ?? NotReported);
    }

    /// <summary>Relatório para copiar. Não inclui número de série.</summary>
    public static string BuildReport(IEnumerable<DiskHealth> disks, bool elevated)
    {
        var sb = new StringBuilder();
        sb.AppendLine(L.T("Saúde dos discos") + " • LiberaEspaço • " + DateTime.Now.ToString("g"));
        if (!elevated) sb.AppendLine(L.T("Lido sem administrador: parte dos dados pode faltar."));
        foreach (var d in disks)
        {
            sb.AppendLine().AppendLine(d.Model);
            sb.AppendLine("  " + string.Join(" • ", new[] { KindText(d.Kind), SizeText(d.Size), LettersText(d) }.Where(s => s.Length > 0)));
            sb.AppendLine("  " + L.T("Estado") + ": " + StateText(d.State) + ". " + string.Join(" ", d.Reasons));
            foreach (var (name, value) in MainRows(d).Concat(DetailRows(d))) sb.AppendLine("  " + name + ": " + value);
            foreach (var a in d.Smart) sb.AppendLine("  SMART " + a.Id + " " + a.Name + ": " + a.Current + " / " + a.Worst + " / " + a.ThresholdText + " / " + a.RawText);
        }
        return sb.ToString();
    }
}

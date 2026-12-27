using System.Numerics;
using System.Runtime.InteropServices;
using LiberaEspaco.Native;
using Microsoft.Win32;

namespace LiberaEspaco.Services;

/// <summary>Lê a ficha do computador por registro e APIs nativas. Só leitura, sem processos externos.</summary>
public static class SystemInfoService
{
    private const string DisplayClass = "{4d36e968-e325-11ce-bfc1-08002be10318}";

    public static TimeSpan Uptime => TimeSpan.FromMilliseconds(Environment.TickCount64);

    /// <summary>Primeira parte: o que vem do registro e da memória, em milissegundos.</summary>
    public static SystemReport ReadFast() => new()
    {
        Cpu = Try("processador", ReadCpu),
        Memory = Try("memória", ReadMemory),
        Gpus = Try("placa de vídeo", ReadGpus) ?? [],
        Board = Try("placa-mãe", ReadBoard),
        Windows = Try("Windows", ReadWindows),
        IsPartial = true
    };

    /// <summary>Segunda parte: monitores e segurança dependem de drivers, então têm tempo limite.</summary>
    public static async Task<SystemReport> CompleteAsync(SystemReport fast)
    {
        var monitors = WithTimeout("monitores", ReadMonitors);
        var secureBoot = WithTimeout("Secure Boot", ReadSecureBoot);
        var tpm = WithTimeout("TPM", ReadTpm);
        await Task.WhenAll(monitors, secureBoot, tpm);
        return fast with { Monitors = monitors.Result ?? [], Security = new(secureBoot.Result ?? "", tpm.Result ?? ""), IsPartial = false };
    }

    private static async Task<T?> WithTimeout<T>(string what, Func<T> read) where T : class
    {
        try { return await Task.Run(() => Try(what, read)).WaitAsync(TimeSpan.FromSeconds(5)); }
        catch (TimeoutException) { Log.Warn("Meu computador: tempo esgotado ao ler " + what); return null; }
    }

    private static T? Try<T>(string what, Func<T> read) where T : class
    {
        try { return read(); }
        catch (Exception ex) { Log.Error("Meu computador: falha ao ler " + what, ex); return null; }
    }

    private static CpuInfo ReadCpu()
    {
        using var k = RegistryPath.Open(@"HKLM\HARDWARE\DESCRIPTION\System\CentralProcessor\0");
        var name = SystemReport.CleanCpuName(RegistryPath.ReadString(k, "ProcessorNameString"));
        uint len = 0;
        SystemInfoNative.GetLogicalProcessorInformationEx(0, null, ref len);
        var buffer = new byte[len];
        int cores = 0, threads = 0;
        if (len > 0 && SystemInfoNative.GetLogicalProcessorInformationEx(0, buffer, ref len))
            (cores, threads) = CountCores(buffer.AsSpan(0, (int)len));
        return new(name, cores, threads);
    }

    /// <summary>Um registro RelationProcessorCore por núcleo; os bits da máscara são os threads dele.</summary>
    internal static (int Cores, int Threads) CountCores(ReadOnlySpan<byte> b)
    {
        int cores = 0, threads = 0;
        for (var pos = 0; pos + 32 <= b.Length;)
        {
            var size = BitConverter.ToInt32(b.Slice(pos + 4, 4));
            if (size < 32 || pos + size > b.Length) break;
            if (BitConverter.ToInt32(b.Slice(pos, 4)) == 0)
            {
                cores++;
                var groups = BitConverter.ToUInt16(b.Slice(pos + 30, 2));
                for (var g = 0; g < groups && 32 + g * 16 + 8 <= size; g++)
                    threads += BitOperations.PopCount(BitConverter.ToUInt64(b.Slice(pos + 32 + g * 16, 8)));
            }
            pos += size;
        }
        return (cores, threads);
    }

    private static MemoryInfo ReadMemory()
    {
        const uint rsmb = 0x52534D42;
        var modules = new List<MemoryModule>();
        var slots = 0;
        var size = SystemInfoNative.GetSystemFirmwareTable(rsmb, 0, null, 0);
        if (size > 0)
        {
            var raw = new byte[size];
            if (SystemInfoNative.GetSystemFirmwareTable(rsmb, 0, raw, size) == size) (modules, slots) = SmbiosMemory.Parse(raw);
        }
        long total = SystemInfoNative.GetPhysicallyInstalledSystemMemory(out var kb) ? (long)kb << 10 : modules.Sum(m => m.Bytes);
        if (total == 0) total = SystemUsage.ReadMemory()?.Total ?? 0;
        return new(total, modules, slots);
    }

    private static IReadOnlyList<GpuInfo> ReadGpus()
    {
        const uint flags = SystemInfoNative.CM_GETIDLIST_FILTER_CLASS | SystemInfoNative.CM_GETIDLIST_FILTER_PRESENT;
        if (SystemInfoNative.CM_Get_Device_ID_List_SizeW(out var len, DisplayClass, flags) != 0 || len < 2) return [];
        var ids = new char[len];
        if (SystemInfoNative.CM_Get_Device_ID_ListW(DisplayClass, ids, len, flags) != 0) return [];
        var list = new List<(GpuInfo Gpu, bool Real)>();
        foreach (var id in new string(ids).Split('\0', StringSplitOptions.RemoveEmptyEntries))
        {
            if (SystemInfoNative.CM_Locate_DevNodeW(out var dev, id, 0) != 0) continue;
            var buf = new char[256];
            var bytes = (uint)buf.Length * 2;
            if (SystemInfoNative.CM_Get_DevNode_Registry_PropertyW(dev, SystemInfoNative.CM_DRP_DRIVER, out _, buf, ref bytes, 0) != 0) continue;
            using var k = RegistryPath.Open(@"HKLM\SYSTEM\CurrentControlSet\Control\Class\" + new string(buf).Split('\0')[0]);
            var name = SystemReport.Clean(RegistryPath.ReadString(k, "DriverDesc"));
            if (k is null || name.Length == 0) continue;
            var shared = SystemReport.IsIntelIntegrated(id, name);
            var version = SystemReport.FriendlyDriverVersion(RegistryPath.ReadString(k, "DriverVersion"), id.Contains("VEN_10DE", StringComparison.OrdinalIgnoreCase));
            var basic = RegistryPath.ReadString(k, "MatchingDeviceId").StartsWith(@"pci\cc_03", StringComparison.OrdinalIgnoreCase);
            list.Add((new(name, shared ? null : ReadVram(k), shared, version, SystemReport.ParseUsDate(RegistryPath.ReadString(k, "DriverDate")), basic),
                id.StartsWith(@"PCI\", StringComparison.OrdinalIgnoreCase)));
        }
        // adaptadores virtuais (Parsec, área remota) só aparecem quando não há placa de verdade
        var real = list.Any(x => x.Real);
        return list.Where(x => x.Real || !real).Select(x => x.Gpu).OrderByDescending(g => g.VramBytes ?? 0).ToList();
    }

    /// <summary>qwMemorySize tem 64 bits; o MemorySize antigo para em 4 GB e só serve abaixo disso.</summary>
    private static long? ReadVram(RegistryKey k)
    {
        if (ToLong(k.GetValue("HardwareInformation.qwMemorySize")) is > 0 and var q) return q;
        return ToLong(k.GetValue("HardwareInformation.MemorySize")) is > 0 and < 0xFFE00000 and var m ? m : null;
    }

    private static long ToLong(object? v) => v switch
    {
        long l => l,
        int i => (uint)i,
        byte[] { Length: >= 8 } b => BitConverter.ToInt64(b, 0),
        byte[] { Length: >= 4 } b => BitConverter.ToUInt32(b, 0),
        _ => 0
    };

    private static BoardInfo ReadBoard()
    {
        using var k = RegistryPath.Open(@"HKLM\HARDWARE\DESCRIPTION\System\BIOS");
        string Read(string name) => SystemReport.Clean(RegistryPath.ReadString(k, name));
        var model = Read("BaseBoardProduct");
        var product = Read("SystemProductName");
        var maker = SystemReport.CleanMaker(Read("SystemManufacturer"));
        var pc = product.Length == 0 || product.Equals(model, StringComparison.OrdinalIgnoreCase) ? ""
            : product.StartsWith(maker, StringComparison.OrdinalIgnoreCase) ? product : maker + " " + product;
        var portable = int.TryParse(RegistryPath.ReadString(k, "EnclosureType"), out var t) && t is 8 or 9 or 10 or 11 or 14 or 30 or 31 or 32;
        return new(SystemReport.CleanMaker(Read("BaseBoardManufacturer")), model, Read("BIOSVersion"), SystemReport.ParseUsDate(Read("BIOSReleaseDate")), pc, portable);
    }

    private static WindowsInfo ReadWindows()
    {
        using var k = RegistryPath.Open(@"HKLM\SOFTWARE\Microsoft\Windows NT\CurrentVersion");
        string Read(string name) => RegistryPath.ReadString(k, name);
        var build = Read("CurrentBuildNumber");
        int.TryParse(build, out var n);
        var edition = SystemReport.WindowsEdition(Read("ProductName"), n, Read("InstallationType").Contains("Server", StringComparison.OrdinalIgnoreCase));
        var ubr = Read("UBR");
        var version = Read("DisplayVersion");
        DateTime? installed = k?.GetValue("InstallDate") is int i && i != 0 ? DateTimeOffset.FromUnixTimeSeconds((uint)i).LocalDateTime : null;
        return new(edition, version.Length > 0 ? version : Read("ReleaseId"), ubr.Length > 0 && build.Length > 0 ? build + "." + ubr : build, installed);
    }

    private static string ReadSecureBoot()
    {
        if (SystemInfoNative.GetFirmwareType(out var type) && type == 1) return "legacy";
        using var k = RegistryPath.Open(@"HKLM\SYSTEM\CurrentControlSet\Control\SecureBoot\State");
        return k?.GetValue("UEFISecureBootEnabled") is int v ? (v == 1 ? "on" : "off") : "";
    }

    private static string ReadTpm()
    {
        const uint notFound = 0x8028400F;
        var r = SystemInfoNative.Tbsi_GetDeviceInfo((uint)Marshal.SizeOf<SystemInfoNative.TPM_DEVICE_INFO>(), out var info);
        if (r == notFound) return "none";
        return r != 0 ? "" : info.tpmVersion switch { 1 => "1.2", 2 => "2.0", _ => "" };
    }

    private static IReadOnlyList<MonitorInfo> ReadMonitors()
    {
        const uint flags = SystemInfoNative.QDC_ONLY_ACTIVE_PATHS;
        if (SystemInfoNative.GetDisplayConfigBufferSizes(flags, out var np, out var nm) != 0) return [];
        var paths = new SystemInfoNative.PathInfo[np];
        var modes = new SystemInfoNative.ModeInfo[nm];
        if (SystemInfoNative.QueryDisplayConfig(flags, ref np, paths, ref nm, modes, IntPtr.Zero) != 0) return [];
        var list = new List<MonitorInfo>();
        foreach (var p in paths.Take((int)np))
        {
            if (p.SourceModeIndex >= nm || modes[p.SourceModeIndex] is not { InfoType: SystemInfoNative.ModeInfoSource } mode) continue;
            var target = new SystemInfoNative.TargetName { FriendlyName = "", DevicePath = "", Header = new() { Type = 2, Size = (uint)Marshal.SizeOf<SystemInfoNative.TargetName>(), Adapter = p.TargetAdapter, Id = p.TargetId } };
            var name = SystemInfoNative.DisplayConfigGetDeviceInfo(ref target) == 0 ? SystemReport.Clean(target.FriendlyName) : "";
            if (name.Length == 0) name = p.OutputTechnology is 0x80000000 or 6 or 11 ? L.T("Tela interna") : L.T("Monitor sem nome");
            var hz = p.RefreshDenominator > 0 ? (double)p.RefreshNumerator / p.RefreshDenominator : 0;
            var source = new SystemInfoNative.SourceName { GdiDeviceName = "", Header = new() { Type = 1, Size = (uint)Marshal.SizeOf<SystemInfoNative.SourceName>(), Adapter = p.SourceAdapter, Id = p.SourceId } };
            var max = SystemInfoNative.DisplayConfigGetDeviceInfo(ref source) == 0 ? MaxRefresh(source.GdiDeviceName, mode.Width, mode.Height) : 0;
            list.Add(new(name, (int)mode.Width, (int)mode.Height, hz, max));
        }
        return list;
    }

    /// <summary>Maior taxa que o Windows oferece para o monitor na resolução atual.</summary>
    private static int MaxRefresh(string device, uint width, uint height)
    {
        const int devModeSize = 220;
        var dm = new byte[devModeSize];
        BitConverter.TryWriteBytes(dm.AsSpan(68), (ushort)devModeSize);
        var max = 0;
        for (var i = 0; i < 5000 && SystemInfoNative.EnumDisplaySettingsW(device, i, dm); i++)
        {
            var interlaced = (BitConverter.ToUInt32(dm, 180) & 2) != 0;
            if (!interlaced && BitConverter.ToUInt32(dm, 172) == width && BitConverter.ToUInt32(dm, 176) == height)
                max = Math.Max(max, BitConverter.ToInt32(dm, 184));
        }
        return max;
    }
}

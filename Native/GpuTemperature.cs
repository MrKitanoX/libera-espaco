using System.Globalization;
using System.Runtime.InteropServices;
using System.Text.RegularExpressions;

namespace LiberaEspaco.Native;

/// <summary>Temperatura da placa de vídeo pelo driver de vídeo do Windows (a mesma do Gerenciador de Tarefas). Vale para qualquer marca, sem administrador.</summary>
internal static partial class GpuTemperature
{
    private const int AdapterPerfData = 62;

    [StructLayout(LayoutKind.Sequential)] private struct OpenAdapter { public uint LuidLow; public int LuidHigh; public uint Adapter; }
    [StructLayout(LayoutKind.Sequential)] private struct CloseAdapter { public uint Adapter; }
    [StructLayout(LayoutKind.Sequential)] private struct QueryAdapter { public uint Adapter; public int Type; public IntPtr Data; public uint Size; }

    /// <summary>D3DKMT_ADAPTER_PERFDATA. Temperature em décimos de grau.</summary>
    [StructLayout(LayoutKind.Sequential)]
    private struct PerfData
    {
        public uint PhysicalAdapterIndex;
        public ulong MemoryFrequency, MaxMemoryFrequency, MaxMemoryFrequencyOC, MemoryBandwidth, PcieBandwidth;
        public uint FanRpm, Power, Temperature;
        public byte PowerStateOverride;
    }

    [DllImport("gdi32.dll", ExactSpelling = true)] private static extern int D3DKMTOpenAdapterFromLuid(ref OpenAdapter data);
    [DllImport("gdi32.dll", ExactSpelling = true)] private static extern int D3DKMTCloseAdapter(ref CloseAdapter data);
    [DllImport("gdi32.dll", ExactSpelling = true)] private static extern int D3DKMTQueryAdapterInfo(ref QueryAdapter data);

    [GeneratedRegex(@"luid_0x([0-9a-f]+)_0x([0-9a-f]+)", RegexOptions.IgnoreCase)]
    private static partial Regex LuidRx();

    /// <summary>Placa de uma instância dos contadores do Windows, como "luid_0x00000000_0x0000D3F1_phys_0".</summary>
    internal static (int High, uint Low)? Luid(string instance)
    {
        var m = LuidRx().Match(instance);
        return m.Success && uint.TryParse(m.Groups[1].Value, NumberStyles.HexNumber, null, out var high) && uint.TryParse(m.Groups[2].Value, NumberStyles.HexNumber, null, out var low)
            ? (unchecked((int)high), low) : null;
    }

    /// <summary>Graus Celsius, ou null quando o driver não informa (ele devolve zero).</summary>
    public static double? Read(string instance)
    {
        if (Luid(instance) is not { } luid) return null;
        var open = new OpenAdapter { LuidLow = luid.Low, LuidHigh = luid.High };
        if (D3DKMTOpenAdapterFromLuid(ref open) != 0) return null;
        var size = Marshal.SizeOf<PerfData>();
        var buffer = Marshal.AllocHGlobal(size);
        try
        {
            Marshal.StructureToPtr(new PerfData(), buffer, false);
            var query = new QueryAdapter { Adapter = open.Adapter, Type = AdapterPerfData, Data = buffer, Size = (uint)size };
            if (D3DKMTQueryAdapterInfo(ref query) != 0) return null;
            return FromTenths(Marshal.PtrToStructure<PerfData>(buffer).Temperature);
        }
        finally
        {
            Marshal.FreeHGlobal(buffer);
            var close = new CloseAdapter { Adapter = open.Adapter };
            _ = D3DKMTCloseAdapter(ref close);
        }
    }

    internal static double? FromTenths(uint tenths) => tenths is > 0 and < 1500 ? tenths / 10.0 : null;
}

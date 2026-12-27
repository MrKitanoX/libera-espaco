using System.Runtime.InteropServices;

namespace LiberaEspaco.Native;

/// <summary>Contadores de desempenho do Windows (PDH), os mesmos do Gerenciador de Tarefas. Não exigem administrador.</summary>
internal sealed class PerfCounters : IDisposable
{
    private const uint FormatDouble = 0x200, FormatNoCap100 = 0x8000, MoreData = 0x800007D2;
    private IntPtr _query;

    [StructLayout(LayoutKind.Sequential)]
    private struct Item { public IntPtr Name; public uint Status; public double Value; }

    [DllImport("pdh.dll", CharSet = CharSet.Unicode, ExactSpelling = true)] private static extern uint PdhOpenQueryW(string? source, IntPtr user, out IntPtr query);
    [DllImport("pdh.dll", CharSet = CharSet.Unicode, ExactSpelling = true)] private static extern uint PdhAddEnglishCounterW(IntPtr query, string path, IntPtr user, out IntPtr counter);
    [DllImport("pdh.dll", ExactSpelling = true)] private static extern uint PdhCollectQueryData(IntPtr query);
    [DllImport("pdh.dll", CharSet = CharSet.Unicode, ExactSpelling = true)] private static extern uint PdhGetFormattedCounterArrayW(IntPtr counter, uint format, ref uint size, out uint count, IntPtr buffer);
    [DllImport("pdh.dll", ExactSpelling = true)] private static extern uint PdhCloseQuery(IntPtr query);

    public PerfCounters() { if (PdhOpenQueryW(null, IntPtr.Zero, out _query) != 0) _query = IntPtr.Zero; }

    /// <summary>Zero se este PC não tem o contador (máquina virtual, driver antigo).</summary>
    public IntPtr Add(string path) => _query != IntPtr.Zero && PdhAddEnglishCounterW(_query, path, IntPtr.Zero, out var c) == 0 ? c : IntPtr.Zero;

    public bool Collect() => _query != IntPtr.Zero && PdhCollectQueryData(_query) == 0;

    /// <summary>Valor de cada instância; as que não têm leitura válida ficam de fora.</summary>
    public static List<(string Instance, double Value)> Read(IntPtr counter)
    {
        var list = new List<(string, double)>();
        if (counter == IntPtr.Zero) return list;
        uint size = 0;
        // entre uma chamada e outra podem surgir instâncias novas: tenta de novo com o tamanho atualizado
        for (var attempt = 0; attempt < 3; attempt++)
        {
            var buffer = size == 0 ? IntPtr.Zero : Marshal.AllocHGlobal((int)size);
            try
            {
                var status = PdhGetFormattedCounterArrayW(counter, FormatDouble | FormatNoCap100, ref size, out var count, buffer);
                if (status == MoreData) continue;
                if (status != 0 || buffer == IntPtr.Zero) return list;
                var step = Marshal.SizeOf<Item>();
                for (var i = 0; i < count; i++)
                {
                    var item = Marshal.PtrToStructure<Item>(buffer + i * step);
                    if (item.Status is 0 or 1 && double.IsFinite(item.Value)) list.Add((Marshal.PtrToStringUni(item.Name) ?? "", item.Value));
                }
                return list;
            }
            finally { if (buffer != IntPtr.Zero) Marshal.FreeHGlobal(buffer); }
        }
        return list;
    }

    public void Dispose()
    {
        if (_query != IntPtr.Zero) PdhCloseQuery(_query);
        _query = IntPtr.Zero;
    }
}

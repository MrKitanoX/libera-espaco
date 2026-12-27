using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Text;
using Microsoft.Win32.SafeHandles;

namespace LiberaEspaco.Native;

/// <summary>Junção: uma pasta que aponta para outra, mesmo em outro disco. Os programas não percebem a diferença.</summary>
internal static class Junction
{
    private const uint GenericWrite = 0x40000000, OpenExisting = 3, BackupSemantics = 0x02000000, OpenReparsePoint = 0x00200000, SetReparsePoint = 0x000900A4, MountPointTag = 0xA0000003;

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern SafeFileHandle CreateFileW(string name, uint access, uint share, IntPtr security, uint disposition, uint flags, IntPtr template);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool DeviceIoControl(SafeFileHandle device, uint code, byte[] input, int inputSize, IntPtr output, int outputSize, out int returned, IntPtr overlapped);

    /// <summary>Cria a pasta <paramref name="path"/>, que não pode existir, apontando para <paramref name="target"/>.</summary>
    public static void Create(string path, string target)
    {
        if (Directory.Exists(path) || File.Exists(path)) throw new IOException(L.F("já existe: {0}", path));
        Directory.CreateDirectory(path);
        try
        {
            using var h = CreateFileW(path, GenericWrite, 7, IntPtr.Zero, OpenExisting, BackupSemantics | OpenReparsePoint, IntPtr.Zero);
            if (h.IsInvalid) throw new Win32Exception(Marshal.GetLastPInvokeError());
            var data = Buffer(target);
            if (!DeviceIoControl(h, SetReparsePoint, data, data.Length, IntPtr.Zero, 0, out _, IntPtr.Zero)) throw new Win32Exception(Marshal.GetLastPInvokeError());
        }
        catch { Directory.Delete(path, false); throw; }
    }

    /// <summary>REPARSE_DATA_BUFFER de um ponto de montagem: caminho interno do Windows e caminho legível, cada um terminado em zero.</summary>
    private static byte[] Buffer(string target)
    {
        var full = Path.GetFullPath(target);
        byte[] substitute = Encoding.Unicode.GetBytes(@"\??\" + full), print = Encoding.Unicode.GetBytes(full);
        var b = new byte[16 + substitute.Length + 2 + print.Length + 2];
        BitConverter.TryWriteBytes(b.AsSpan(0), MountPointTag);
        BitConverter.TryWriteBytes(b.AsSpan(4), (ushort)(b.Length - 8));
        BitConverter.TryWriteBytes(b.AsSpan(10), (ushort)substitute.Length);
        BitConverter.TryWriteBytes(b.AsSpan(12), (ushort)(substitute.Length + 2));
        BitConverter.TryWriteBytes(b.AsSpan(14), (ushort)print.Length);
        substitute.CopyTo(b, 16);
        print.CopyTo(b, 16 + substitute.Length + 2);
        return b;
    }

    public static bool IsLink(string path)
    {
        try { return (File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0; }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return false; }
    }

    public static bool PointsTo(string path, string target)
    {
        try { return IsLink(path) && string.Equals(new DirectoryInfo(path).LinkTarget?.TrimEnd('\\'), target.TrimEnd('\\'), StringComparison.OrdinalIgnoreCase); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return false; }
    }
}

using System.Buffers.Binary;
using System.ComponentModel;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace LiberaEspaco.Native;

/// <summary>
/// Consultas somente leitura aos discos (winioctl.h, ntdddisk.h). Devolvem os bytes crus: a análise fica em DiskParsing.
/// Nenhum comando daqui grava no disco ou muda configuração.
/// </summary>
internal static class StorageNative
{
    private const uint GENERIC_READ = 0x80000000, GENERIC_WRITE = 0x40000000;
    private const uint IOCTL_STORAGE_QUERY_PROPERTY = 0x2D1400;
    private const uint IOCTL_STORAGE_PREDICT_FAILURE = 0x2D1100;
    private const uint IOCTL_DISK_GET_DRIVE_GEOMETRY_EX = 0x700A0;
    private const uint IOCTL_VOLUME_GET_VOLUME_DISK_EXTENTS = 0x560000;
    private const uint SMART_RCV_DRIVE_DATA = 0x7C088;

    // STORAGE_PROPERTY_ID
    private const int DeviceProperty = 0, SeekPenaltyProperty = 7, DeviceProtocolSpecificProperty = 50, DeviceTemperatureProperty = 52;

    // STORAGE_PROTOCOL_TYPE / STORAGE_PROTOCOL_NVME_DATA_TYPE / página de log 02h
    private const int ProtocolTypeNvme = 3, NvmeDataTypeLogPage = 2, NvmeLogHealthInfo = 2;
    private const int QueryHeader = 8, ProtocolDataSize = 40, NvmeHealthLogSize = 512;

    private const int SmartInSize = 32, SmartOutHeader = 16, SectorSize = 512;

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern SafeFileHandle CreateFileW(string name, uint access, uint share, IntPtr security, uint disposition, uint flags, IntPtr template);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool DeviceIoControl(SafeFileHandle device, uint code, byte[]? input, int inputSize, byte[]? output, int outputSize, out int returned, IntPtr overlapped);

    /// <summary>Abre o disco. Sem readWrite não pede acesso ao conteúdo e funciona sem administrador.</summary>
    public static SafeFileHandle? OpenDisk(int number, bool readWrite, out int error)
        => Open(@"\\.\PhysicalDrive" + number, readWrite ? GENERIC_READ | GENERIC_WRITE : 0, out error);

    private static SafeFileHandle? Open(string path, uint access, out int error)
    {
        var h = CreateFileW(path, access, 3 /* leitura e escrita compartilhadas */, IntPtr.Zero, 3 /* OPEN_EXISTING */, 0, IntPtr.Zero);
        error = h.IsInvalid ? Marshal.GetLastWin32Error() : 0;
        if (!h.IsInvalid) return h;
        h.Dispose();
        return null;
    }

    private static byte[]? Call(SafeFileHandle h, uint code, byte[]? input, int outputSize, out int error)
    {
        var output = new byte[outputSize];
        if (!DeviceIoControl(h, code, input, input?.Length ?? 0, output, output.Length, out var n, IntPtr.Zero))
        {
            error = Marshal.GetLastWin32Error();
            return null;
        }
        error = 0;
        return output[..Math.Clamp(n, 0, output.Length)];
    }

    private static byte[]? Query(SafeFileHandle h, int property, int size, out int error)
    {
        var q = new byte[12];
        BinaryPrimitives.WriteInt32LittleEndian(q, property);
        return Call(h, IOCTL_STORAGE_QUERY_PROPERTY, q, size, out error);
    }

    public static byte[]? DeviceDescriptor(SafeFileHandle h, out int error) => Query(h, DeviceProperty, 4096, out error);
    public static byte[]? SeekPenalty(SafeFileHandle h, out int error) => Query(h, SeekPenaltyProperty, 12, out error);
    public static byte[]? Temperature(SafeFileHandle h, out int error) => Query(h, DeviceTemperatureProperty, 24 + 16 * 16, out error);
    public static byte[]? Geometry(SafeFileHandle h, out int error) => Call(h, IOCTL_DISK_GET_DRIVE_GEOMETRY_EX, null, 256, out error);
    public static byte[]? PredictFailure(SafeFileHandle h, out int error) => Call(h, IOCTL_STORAGE_PREDICT_FAILURE, null, 516, out error);

    /// <summary>STORAGE_PROTOCOL_DATA_DESCRIPTOR com a página SMART/Health do NVMe.</summary>
    public static byte[]? NvmeHealth(SafeFileHandle h, out int error)
    {
        var b = new byte[QueryHeader + ProtocolDataSize + NvmeHealthLogSize];
        var s = b.AsSpan();
        BinaryPrimitives.WriteInt32LittleEndian(s, DeviceProtocolSpecificProperty);
        BinaryPrimitives.WriteInt32LittleEndian(s[8..], ProtocolTypeNvme);
        BinaryPrimitives.WriteInt32LittleEndian(s[12..], NvmeDataTypeLogPage);
        BinaryPrimitives.WriteInt32LittleEndian(s[16..], NvmeLogHealthInfo);
        BinaryPrimitives.WriteInt32LittleEndian(s[24..], ProtocolDataSize);     // onde começam os dados, a partir do byte 8
        BinaryPrimitives.WriteInt32LittleEndian(s[28..], NvmeHealthLogSize);
        return Call(h, IOCTL_STORAGE_QUERY_PROPERTY, b, b.Length, out error);
    }

    public static byte[]? SmartAttributes(SafeFileHandle h, out int error) => Smart(h, 0xD0, 1, 1, out error);
    public static byte[]? SmartThresholds(SafeFileHandle h, out int error) => Smart(h, 0xD1, 1, 1, out error);
    public static byte[]? SmartLog(SafeFileHandle h, byte address, byte sectors, out int error) => Smart(h, 0xD5, sectors, address, out error);

    /// <summary>Comando SMART de leitura (SENDCMDINPARAMS, empacotada em 1 byte). Precisa do disco aberto com readWrite.</summary>
    private static byte[]? Smart(SafeFileHandle h, byte feature, byte sectors, byte sectorNumber, out int error)
    {
        var size = sectors * SectorSize;
        var q = new byte[SmartInSize + 1];
        BinaryPrimitives.WriteInt32LittleEndian(q, size);
        q[4] = feature;
        q[5] = sectors;
        q[6] = sectorNumber;
        q[7] = 0x4F;        // assinatura SMART nos registradores de cilindro
        q[8] = 0xC2;
        q[9] = 0xA0;
        q[10] = 0xB0;       // SMART_CMD
        var r = Call(h, SMART_RCV_DRIVE_DATA, q, SmartOutHeader + size, out error);
        if (r is null || r.Length < SmartOutHeader + size) return null;
        if (r[4] != 0) return null;     // DRIVERSTATUS.bDriverError
        return r[SmartOutHeader..];
    }

    /// <summary>Números dos discos físicos que guardam a unidade (ex.: 'C').</summary>
    public static byte[]? VolumeExtents(char letter, out int error)
    {
        using var h = Open(@"\\.\" + letter + ":", 0, out error);
        return h is null ? null : Call(h, IOCTL_VOLUME_GET_VOLUME_DISK_EXTENTS, null, 8 + 24 * 32, out error);
    }

    public static string ErrorText(int error) => error == 0 ? "ok" : error + " (" + new Win32Exception(error).Message.Trim() + ")";
}

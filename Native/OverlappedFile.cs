using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using Microsoft.Win32.SafeHandles;

namespace LiberaEspaco.Native;

/// <summary>A unidade parou de responder: há operação pendente que nem o cancelamento encerrou.</summary>
public sealed class DiskStalledException : IOException;

/// <summary>
/// Arquivo temporário aberto sem o cache do Windows (NO_BUFFERING + WRITE_THROUGH), que o próprio sistema apaga ao fechar,
/// com fila de operações assíncronas (overlapped) atendida por uma porta de conclusão numa única thread.
/// </summary>
internal sealed class OverlappedFile : IDisposable
{
    private const uint GenericRead = 0x80000000, GenericWrite = 0x40000000, CreateNew = 1;
    private const uint NoBuffering = 0x20000000, WriteThrough = 0x80000000, Overlapped = 0x40000000, DeleteOnClose = 0x04000000, OpenReparsePoint = 0x00200000;
    private const int ErrorIoPending = 997, OverlappedSize = 32;
    private static readonly TimeSpan StallLimit = TimeSpan.FromSeconds(10);

    private readonly SafeFileHandle _file;
    private IntPtr _port;

    private OverlappedFile(SafeFileHandle file, IntPtr port) { _file = file; _port = port; }

    /// <summary>Cria o arquivo (falha se já existir, então nunca sobrescreve nada) com o tamanho pedido.</summary>
    public static OverlappedFile Create(string path, long size)
    {
        var file = CreateFileW(path, GenericRead | GenericWrite, 0, IntPtr.Zero, CreateNew,
            NoBuffering | WriteThrough | Overlapped | DeleteOnClose | OpenReparsePoint, IntPtr.Zero);
        if (file.IsInvalid) throw new Win32Exception(Marshal.GetLastWin32Error());
        try
        {
            // arquivo comprimido passaria pelo cache: a pasta raiz pode ter a compactação do NTFS ligada
            if ((File.GetAttributes(file) & FileAttributes.Compressed) != 0)
            {
                using var done = new ManualResetEvent(false);
                var ov = Marshal.AllocHGlobal(OverlappedSize);
                try
                {
                    PrepareOverlapped(ov, 0, done.SafeWaitHandle.DangerousGetHandle());
                    ushort none = 0;
                    if (!DeviceIoControl(file, 0x9C040, ref none, 2, IntPtr.Zero, 0, IntPtr.Zero, ov) && Marshal.GetLastWin32Error() != ErrorIoPending)
                        throw new Win32Exception(Marshal.GetLastWin32Error());
                    if (!GetOverlappedResult(file, ov, out _, true)) throw new Win32Exception(Marshal.GetLastWin32Error());
                }
                finally { Marshal.FreeHGlobal(ov); }
            }
            if (!SetFileInformationByHandle(file, 6 /* FileEndOfFileInfo */, ref size, 8)) throw new Win32Exception(Marshal.GetLastWin32Error());
            var port = CreateIoCompletionPort(file, IntPtr.Zero, UIntPtr.Zero, 1);
            if (port == IntPtr.Zero) throw new Win32Exception(Marshal.GetLastWin32Error());
            return new OverlappedFile(file, port);
        }
        catch { file.Dispose(); throw; }
    }

    /// <summary>
    /// Mantém <paramref name="queue"/> operações em andamento até atingir o total de bytes ou o tempo. O relógio só corre entre o
    /// primeiro envio e a última conclusão; os dados aleatórios são preparados antes.
    /// </summary>
    public (long Bytes, TimeSpan Elapsed) Run(bool write, int block, int queue, long maxBytes, TimeSpan maxTime, Func<long, long> offsetOf,
        Action<double>? progress, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        queue = (int)Math.Min(queue, Math.Max(1, maxBytes / block));
        // VirtualAlloc devolve memória alinhada à página, o que atende a qualquer tamanho de setor aceito (até 4096)
        var memory = VirtualAlloc(IntPtr.Zero, (UIntPtr)((ulong)block * (ulong)queue), 0x3000, 4);
        if (memory == IntPtr.Zero) throw new OutOfMemoryException();
        var overlapped = Marshal.AllocHGlobal(OverlappedSize * queue);
        var inFlight = 0;
        try
        {
            if (write)
            {
                var random = new byte[block];
                for (var i = 0; i < queue; i++)
                {
                    RandomNumberGenerator.Fill(random);
                    Marshal.Copy(random, 0, memory + (nint)i * block, block);
                }
            }
            var free = new Stack<int>(Enumerable.Range(0, queue));
            var stamp = Random.Shared.NextInt64();
            long submitted = 0, completed = 0, count = 0;
            int error = 0;
            bool cancelled = false, stalled = false;
            TimeSpan last = TimeSpan.Zero, lastReport = TimeSpan.Zero, end = TimeSpan.Zero;
            var clock = Stopwatch.StartNew();

            while (true)
            {
                var stop = error != 0 || cancelled || stalled || clock.Elapsed >= maxTime;
                while (!stop && free.Count > 0 && submitted + block <= maxBytes)
                {
                    var slot = free.Pop();
                    var buffer = memory + (nint)slot * block;
                    var ov = overlapped + slot * OverlappedSize;
                    // cada 4 KB fica diferente do anterior, para a unidade não ganhar com dados repetidos
                    if (write) for (var p = 0; p < block; p += 4096) Marshal.WriteInt64(buffer + p, stamp++);
                    PrepareOverlapped(ov, offsetOf(count++), IntPtr.Zero);
                    var ok = write ? WriteFile(_file, buffer, (uint)block, IntPtr.Zero, ov) : ReadFile(_file, buffer, (uint)block, IntPtr.Zero, ov);
                    if (!ok && Marshal.GetLastWin32Error() is var code && code != ErrorIoPending)
                    {
                        error = code;
                        free.Push(slot);
                        break;
                    }
                    inFlight++;
                    submitted += block;
                }
                if (inFlight == 0) break;

                var success = GetQueuedCompletionStatus(_port, out var bytes, out _, out var done, 200);
                var status = success ? 0 : Marshal.GetLastWin32Error();
                var now = clock.Elapsed;
                if (done != IntPtr.Zero)
                {
                    inFlight--;
                    free.Push((int)((done - overlapped) / OverlappedSize));
                    last = now;
                    if (success && bytes == block) { completed += block; end = now; }
                    else if (error == 0 && !cancelled && !stalled) error = success ? 38 /* fim de arquivo */ : status;
                }
                else if (now - last > StallLimit)
                {
                    if (stalled) throw new DiskStalledException(); // os buffers ficam de propósito sem liberar (ver finally)
                    stalled = true;
                    last = now;
                    CancelIoEx(_file, IntPtr.Zero);
                }
                if (!cancelled && ct.IsCancellationRequested)
                {
                    cancelled = true;
                    CancelIoEx(_file, IntPtr.Zero);
                }
                if (progress is not null && now - lastReport > TimeSpan.FromMilliseconds(120))
                {
                    lastReport = now;
                    progress(Math.Min(1, Math.Max((double)completed / maxBytes, now / maxTime)));
                }
            }
            ct.ThrowIfCancellationRequested();
            if (stalled) throw new DiskStalledException();
            if (error != 0) throw new Win32Exception(error);
            return (completed, end);
        }
        finally
        {
            // com operação pendente o kernel ainda pode escrever aqui: vazar é mais seguro que liberar
            if (inFlight == 0)
            {
                Marshal.FreeHGlobal(overlapped);
                VirtualFree(memory, UIntPtr.Zero, 0x8000);
            }
        }
    }

    private static void PrepareOverlapped(IntPtr ov, long offset, IntPtr evt)
    {
        Marshal.WriteInt64(ov, 0, 0);
        Marshal.WriteInt64(ov, 8, 0);
        Marshal.WriteInt64(ov, 16, offset);
        Marshal.WriteIntPtr(ov, 24, evt);
    }

    public void Dispose()
    {
        _file.Dispose();
        if (_port != IntPtr.Zero) CloseHandle(_port);
        _port = IntPtr.Zero;
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern SafeFileHandle CreateFileW(string name, uint access, uint share, IntPtr security, uint disposition, uint flags, IntPtr template);
    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool ReadFile(SafeFileHandle file, IntPtr buffer, uint bytes, IntPtr read, IntPtr overlapped);
    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool WriteFile(SafeFileHandle file, IntPtr buffer, uint bytes, IntPtr written, IntPtr overlapped);
    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern IntPtr CreateIoCompletionPort(SafeFileHandle file, IntPtr port, UIntPtr key, uint threads);
    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool GetQueuedCompletionStatus(IntPtr port, out uint bytes, out UIntPtr key, out IntPtr overlapped, uint timeoutMs);
    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool CancelIoEx(SafeFileHandle file, IntPtr overlapped);
    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool GetOverlappedResult(SafeFileHandle file, IntPtr overlapped, out uint bytes, bool wait);
    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool SetFileInformationByHandle(SafeFileHandle file, int infoClass, ref long info, uint size);
    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool DeviceIoControl(SafeFileHandle file, uint code, ref ushort input, uint inputSize, IntPtr output, uint outputSize, IntPtr returned, IntPtr overlapped);
    [DllImport("kernel32.dll")]
    private static extern bool CloseHandle(IntPtr handle);
    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern IntPtr VirtualAlloc(IntPtr address, UIntPtr size, uint type, uint protect);
    [DllImport("kernel32.dll")]
    private static extern bool VirtualFree(IntPtr address, UIntPtr size, uint type);
}

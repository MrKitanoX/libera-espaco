using System.Runtime.InteropServices;

namespace LiberaEspaco.Native;

/// <summary>Envia arquivos e pastas para a Lixeira (SHFileOperation com FOF_ALLOWUNDO), sem diálogos.</summary>
public static class RecycleBin
{
    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct SHFILEOPSTRUCT
    {
        public IntPtr hwnd;
        public uint wFunc;
        [MarshalAs(UnmanagedType.LPWStr)] public string pFrom;
        [MarshalAs(UnmanagedType.LPWStr)] public string? pTo;
        public ushort fFlags;
        [MarshalAs(UnmanagedType.Bool)] public bool fAnyOperationsAborted;
        public IntPtr hNameMappings;
        [MarshalAs(UnmanagedType.LPWStr)] public string? lpszProgressTitle;
    }

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    private static extern int SHFileOperationW(ref SHFILEOPSTRUCT lpFileOp);

    private const uint FO_DELETE = 0x0003;
    private const ushort FOF_SILENT = 0x0004, FOF_NOCONFIRMATION = 0x0010, FOF_ALLOWUNDO = 0x0040, FOF_NOERRORUI = 0x0400, FOF_WANTNUKEWARNING = 0x4000;

    /// <summary>Move para a Lixeira. Retorna falso se algo ficou para trás (arquivo em uso, sem permissão, unidade sem Lixeira).</summary>
    public static bool Send(string path, out string error)
    {
        error = "";
        if (!File.Exists(path) && !Directory.Exists(path)) return true;
        if (!HasRecycleBin(path)) { error = "a unidade não tem Lixeira"; return false; }
        var op = new SHFILEOPSTRUCT
        {
            wFunc = FO_DELETE,
            pFrom = path.TrimEnd('\\') + "\0\0",
            // FOF_WANTNUKEWARNING faz a operação falhar (em vez de apagar de vez) quando o item é grande demais para a Lixeira
            fFlags = FOF_ALLOWUNDO | FOF_NOCONFIRMATION | FOF_SILENT | FOF_NOERRORUI | FOF_WANTNUKEWARNING
        };
        int rc;
        try { rc = SHFileOperationW(ref op); }
        catch (Exception ex) { error = ex.Message; return false; }
        var gone = !File.Exists(path) && !Directory.Exists(path);
        if (gone) return true;
        error = op.fAnyOperationsAborted ? "operação interrompida" : rc != 0 ? "código 0x" + rc.ToString("X") + " (arquivo em uso ou sem permissão)" : "alguns arquivos continuam no lugar";
        return false;
    }

    /// <summary>Unidades fixas locais têm Lixeira; rede e removíveis em geral não.</summary>
    public static bool HasRecycleBin(string path)
    {
        try
        {
            var root = Path.GetPathRoot(Path.GetFullPath(path));
            if (string.IsNullOrEmpty(root) || root.StartsWith(@"\\")) return false;
            return new DriveInfo(root).DriveType == DriveType.Fixed;
        }
        catch { return false; }
    }
}

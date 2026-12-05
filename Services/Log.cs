using System.Text;

namespace LiberaEspaco.Services;

public static class Log
{
    private static readonly object Gate = new();

    /// <summary>Modo portable: existe um arquivo "portable.txt" ao lado do executável; logs e backups ficam em .\data.</summary>
    public static bool IsPortable { get; }
    public static string DataRoot { get; }
    public static string LogDirectory { get; }
    public static string BackupDirectory { get; }

    static Log()
    {
        string exeDir;
        try { exeDir = Path.GetDirectoryName(Environment.ProcessPath ?? "") ?? AppContext.BaseDirectory ?? ""; } catch { exeDir = ""; }
        IsPortable = exeDir.Length > 0 && File.Exists(Path.Combine(exeDir, "portable.txt"));
        // LIBERAESPACO_DATA_DIR: usado pelos testes automatizados para nunca tocar nas configurações reais
        var overrideRoot = Environment.GetEnvironmentVariable("LIBERAESPACO_DATA_DIR");
        DataRoot = !string.IsNullOrWhiteSpace(overrideRoot) ? overrideRoot
            : IsPortable
            ? Path.Combine(exeDir, "data")
            : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "LiberaEspaco");
        LogDirectory = Path.Combine(DataRoot, "logs");
        BackupDirectory = Path.Combine(DataRoot, "backups");
    }

    // propriedade (não campo): campos estáticos são inicializados antes do construtor estático definir LogDirectory
    private static string LogFile => Path.Combine(LogDirectory, "libera-espaco-" + DateTime.Now.ToString("yyyyMMdd") + ".log");

    public static event Action<string>? MessageLogged;

    public static void Info(string message) => Write("INFO ", message);
    public static void Warn(string message) => Write("WARN ", message);
    public static void Error(string message, Exception? ex = null)
        => Write("ERROR", ex is null ? message : message + ": " + ex.GetType().Name + ": " + ex.Message + Environment.NewLine + ex);

    private static void Write(string level, string message)
    {
        var line = DateTime.Now.ToString("HH:mm:ss") + " [" + level + "] " + message;
        try
        {
            lock (Gate)
            {
                Directory.CreateDirectory(LogDirectory);
                File.AppendAllText(LogFile, line + Environment.NewLine, Encoding.UTF8);
            }
        }
        catch
        {
            // o log nunca deve derrubar o aplicativo
        }
        MessageLogged?.Invoke(line);
    }
}

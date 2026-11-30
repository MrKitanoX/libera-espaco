using System.Text;
using System.Text.Json;

namespace LiberaEspaco.Services;

public sealed class ScheduleSettings
{
    public bool Enabled { get; set; }
    /// <summary>daily, weekly ou monthly.</summary>
    public string Frequency { get; set; } = "weekly";
    /// <summary>Dia da semana (0 = domingo) para weekly, dia do mês para monthly.</summary>
    public int Day { get; set; } = 0;
    public string Time { get; set; } = "12:00";
    public List<string> Categories { get; set; } = [];
    public DateTime? LastRun { get; set; }
    public string LastResult { get; set; } = "";
}

/// <summary>Serviços que o LiberaEspaço desativou na página Inicialização (para poder reativar com o mesmo modo).</summary>
public sealed class DisabledService
{
    public string Name { get; set; } = "";
    /// <summary>auto ou delayed-auto.</summary>
    public string OriginalStart { get; set; } = "auto";
}

public sealed class AppSettings
{
    public ScheduleSettings Schedule { get; set; } = new();
    public List<DisabledService> DisabledServices { get; set; } = [];
    public List<string> DuplicateFolders { get; set; } = [];
}

/// <summary>Configurações em settings.json (em %LOCALAPPDATA%\LiberaEspaco ou em .\data no modo portable).</summary>
public static class SettingsService
{
    private static readonly object Gate = new();
    private static AppSettings? _current;
    public static string FilePath => Path.Combine(Log.DataRoot, "settings.json");

    public static AppSettings Current
    {
        get
        {
            lock (Gate)
            {
                if (_current is not null) return _current;
                try
                {
                    if (File.Exists(FilePath))
                        _current = JsonSerializer.Deserialize<AppSettings>(File.ReadAllText(FilePath, Encoding.UTF8), BackupService.JsonOptions);
                }
                catch (Exception ex) { Log.Warn("settings.json ilegível, usando padrões: " + ex.Message); }
                return _current ??= new AppSettings();
            }
        }
    }

    public static void Save()
    {
        lock (Gate)
        {
            try
            {
                Directory.CreateDirectory(Log.DataRoot);
                var tmp = FilePath + ".tmp";
                File.WriteAllText(tmp, JsonSerializer.Serialize(Current, BackupService.JsonOptions), Encoding.UTF8);
                File.Move(tmp, FilePath, true);
            }
            catch (Exception ex) { Log.Error("Falha ao salvar configurações", ex); }
        }
    }
}

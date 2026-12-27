using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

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

/// <summary>Item que o usuário pediu para nunca mais ser sugerido (pasta, arquivo ou chave de registro, com tudo que estiver dentro).</summary>
public sealed class ExclusionEntry
{
    public string Path { get; set; } = "";
    public string Source { get; set; } = "";
    public DateTime Added { get; set; } = DateTime.Now;
}

/// <summary>Números do painel Início.</summary>
public sealed class UsageStats
{
    /// <summary>Apagado de vez pelas limpezas.</summary>
    public long CleanedBytes { get; set; }
    /// <summary>Enviado para a Lixeira (resquícios, sobras, duplicados, arquivos grandes).</summary>
    public long RecycledBytes { get; set; }
    public int ProgramsUninstalled { get; set; }
    public DateTime? LastCleanup { get; set; }
    public long LastCleanupBytes { get; set; }
}

public sealed class AppSettings
{
    public ScheduleSettings Schedule { get; set; } = new();
    public List<DisabledService> DisabledServices { get; set; } = [];
    public List<string> DuplicateFolders { get; set; } = [];
    public List<string> PhotoFolders { get; set; } = [];

    /// <summary>system, dark ou light.</summary>
    public string Theme { get; set; } = "system";
    /// <summary>system, pt ou en.</summary>
    public string Language { get; set; } = "system";
    public bool CheckForUpdates { get; set; } = true;
    public DateTime? LastUpdateCheck { get; set; }
    public string SkippedVersion { get; set; } = "";
    public bool NotifyAutoClean { get; set; } = true;
    /// <summary>Ícone perto do relógio; com ele, fechar a janela só a esconde.</summary>
    public bool TrayIcon { get; set; }
    public bool TrayHintShown { get; set; }
    /// <summary>Avisos de confirmação que o usuário pediu para não mostrar mais.</summary>
    public List<string> SuppressedConfirmations { get; set; } = [];
    public List<ExclusionEntry> Exclusions { get; set; } = [];
    public UsageStats Stats { get; set; } = new();

    /// <summary>Menu lateral só com ícones.</summary>
    public bool NavCollapsed { get; set; }
    public SavedWindow? Window { get; set; }
    public DnsBackup? DnsBackup { get; set; }
}

/// <summary>Configurações em settings.json (em %LOCALAPPDATA%\LiberaEspaco ou em .\data no modo portable).</summary>
public static class SettingsService
{
    private static readonly object Gate = new();
    private static AppSettings? _current;
    public static string FilePath => Path.Combine(Log.DataRoot, "settings.json");

    // sem "WhenWritingDefault": um "false" precisa ser gravado, senão as opções que começam ligadas voltariam a ligar
    private static readonly JsonSerializerOptions Options = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull
    };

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
                        _current = JsonSerializer.Deserialize<AppSettings>(File.ReadAllText(FilePath, Encoding.UTF8), Options);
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
                File.WriteAllText(tmp, JsonSerializer.Serialize(Current, Options), Encoding.UTF8);
                File.Move(tmp, FilePath, true);
            }
            catch (Exception ex) { Log.Error("Falha ao salvar configurações", ex); }
        }
    }

    /// <summary>Soma ao painel o que foi liberado.</summary>
    public static void AddCleaned(long bytes)
    {
        lock (Gate)
        {
            var s = Current.Stats;
            s.CleanedBytes += Math.Max(0, bytes);
            s.LastCleanup = DateTime.Now;
            s.LastCleanupBytes = Math.Max(0, bytes);
        }
        Save();
    }

    public static void AddRecycled(long bytes)
    {
        lock (Gate) Current.Stats.RecycledBytes += Math.Max(0, bytes);
        Save();
    }

    public static void AddUninstalled(int count)
    {
        lock (Gate) Current.Stats.ProgramsUninstalled += Math.Max(0, count);
        Save();
    }
}

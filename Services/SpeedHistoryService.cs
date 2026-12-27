using System.Text.Json;
using LiberaEspaco.Models;

namespace LiberaEspaco.Services;

/// <summary>Últimos testes de velocidade, em internet-history.json. Mais recente primeiro.</summary>
public static class SpeedHistoryService
{
    public const int MaxEntries = 50;
    private static readonly object Gate = new();
    private static readonly JsonSerializerOptions Options = new() { WriteIndented = true };

    public static string FilePath => Path.Combine(Log.DataRoot, "internet-history.json");

    public static List<SpeedTestResult> Load(string? file = null)
    {
        file ??= FilePath;
        lock (Gate)
        {
            try
            {
                if (!File.Exists(file)) return [];
                var all = JsonSerializer.Deserialize<List<SpeedTestResult?>>(File.ReadAllText(file)) ?? [];
                return Trim(all.OfType<SpeedTestResult>());
            }
            catch (JsonException ex)
            {
                Log.Error("Histórico de internet ilegível; guardado como .bad", ex);
                try { File.Move(file, file + ".bad", true); } catch (Exception move) { Log.Warn(move.Message); }
                return [];
            }
            catch (Exception ex) { Log.Error("Falha ao ler o histórico de internet", ex); return []; }
        }
    }

    public static List<SpeedTestResult> Add(SpeedTestResult result, string? file = null)
    {
        file ??= FilePath;
        lock (Gate)
        {
            var all = Trim(Load(file).Prepend(result));
            Directory.CreateDirectory(Path.GetDirectoryName(file)!);
            var temp = file + ".tmp";
            File.WriteAllText(temp, JsonSerializer.Serialize(all, Options));
            File.Move(temp, file, true);
            return all;
        }
    }

    public static void Clear(string? file = null)
    {
        lock (Gate) File.Delete(file ?? FilePath);
    }

    private static List<SpeedTestResult> Trim(IEnumerable<SpeedTestResult> all)
        => all.Where(r => double.IsFinite(r.DownloadMbps) && r.DownloadMbps >= 0).OrderByDescending(r => r.When).Take(MaxEntries).ToList();
}

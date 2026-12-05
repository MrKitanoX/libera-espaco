namespace LiberaEspaco.Services;

/// <summary>
/// "Nunca sugerir este item": caminhos (pastas, arquivos ou chaves de registro) que o usuário pediu para o LiberaEspaço
/// ignorar. Vale para o próprio item e para tudo que estiver dentro dele, em todas as varreduras.
/// </summary>
public static class ExclusionService
{
    private static readonly object Gate = new();
    private static string[]? _snapshot;

    public static event Action? Changed;

    internal static string Norm(string path)
    {
        var p = path.Trim().Replace('/', '\\');
        while (p.Length > 3 && p.EndsWith('\\')) p = p[..^1];
        return p;
    }

    private static string[] Snapshot()
    {
        lock (Gate)
            return _snapshot ??= SettingsService.Current.Exclusions.Select(e => Norm(e.Path)).Where(p => p.Length > 0).ToArray();
    }

    public static bool IsExcluded(string? path) => Matches(path, Snapshot());

    /// <summary>O caminho é a própria exceção ou está dentro dela (sem I/O; as exceções já vêm normalizadas).</summary>
    internal static bool Matches(string? path, IEnumerable<string> normalizedExclusions)
    {
        if (string.IsNullOrWhiteSpace(path)) return false;
        var p = Norm(path);
        foreach (var e in normalizedExclusions)
        {
            if (p.Equals(e, StringComparison.OrdinalIgnoreCase)) return true;
            if (p.Length > e.Length && p.StartsWith(e, StringComparison.OrdinalIgnoreCase) && (e.EndsWith('\\') || p[e.Length] == '\\')) return true;
        }
        return false;
    }

    public static IReadOnlyList<ExclusionEntry> List()
    {
        lock (Gate) return SettingsService.Current.Exclusions.ToList();
    }

    /// <summary>Devolve false se o caminho já estava coberto por uma exceção.</summary>
    public static bool Add(string path, string source)
    {
        if (string.IsNullOrWhiteSpace(path) || IsExcluded(path)) return false;
        lock (Gate)
        {
            SettingsService.Current.Exclusions.Add(new ExclusionEntry { Path = Norm(path), Source = source, Added = DateTime.Now });
            _snapshot = null;
        }
        SettingsService.Save();
        Log.Info("Exceção adicionada (" + source + "): " + path);
        Changed?.Invoke();
        return true;
    }

    public static void Remove(string path)
    {
        lock (Gate)
        {
            SettingsService.Current.Exclusions.RemoveAll(e => Norm(e.Path).Equals(Norm(path), StringComparison.OrdinalIgnoreCase));
            _snapshot = null;
        }
        SettingsService.Save();
        Log.Info("Exceção removida: " + path);
        Changed?.Invoke();
    }

    public static void Clear()
    {
        lock (Gate)
        {
            SettingsService.Current.Exclusions.Clear();
            _snapshot = null;
        }
        SettingsService.Save();
        Changed?.Invoke();
    }

    public static string SourceText(string source) => source switch
    {
        "leftovers" => "Resquícios de programa",
        "orphans" => "Sobras antigas",
        "duplicates" => "Duplicados",
        "large" => "Arquivos grandes",
        "cleanup" => "Liberar espaço",
        "disk" => "Analisador de disco",
        _ => "Adicionada manualmente"
    };
}

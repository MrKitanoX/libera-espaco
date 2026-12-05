using System.Runtime.CompilerServices;

namespace LiberaEspaco.Tests;

/// <summary>
/// Roda antes de qualquer teste: aponta a pasta de dados do LiberaEspaço para uma pasta temporária,
/// para que os testes nunca leiam nem gravem as configurações, logs ou backups reais do usuário.
/// </summary>
internal static class TestSetup
{
    public static readonly string DataDir = Path.Combine(Path.GetTempPath(), "LiberaEspaco.Tests-" + Environment.ProcessId);

    [ModuleInitializer]
    internal static void Init()
    {
        Directory.CreateDirectory(DataDir);
        Environment.SetEnvironmentVariable("LIBERAESPACO_DATA_DIR", DataDir);
    }

    /// <summary>Pasta temporária própria de um teste (apagada no Dispose).</summary>
    public sealed class TempFolder : IDisposable
    {
        public string Path { get; } = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "LiberaEspaco.Tests", Guid.NewGuid().ToString("N"));
        public TempFolder() => Directory.CreateDirectory(Path);

        public string Write(string relative, string content)
        {
            var full = System.IO.Path.Combine(Path, relative);
            Directory.CreateDirectory(System.IO.Path.GetDirectoryName(full)!);
            File.WriteAllText(full, content);
            return full;
        }

        public void Dispose()
        {
            try { Directory.Delete(Path, true); } catch { /* arquivo preso: o Windows limpa o %TEMP% depois */ }
        }
    }
}

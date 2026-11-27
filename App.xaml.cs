using System.Windows;
using System.Windows.Threading;
using LiberaEspaco.Services;

namespace LiberaEspaco;

public partial class App : Application
{
    /// <summary>Nome de programa a varrer automaticamente ao abrir (argumento --scan-ui).</summary>
    public static string? AutoScanTarget { get; private set; }
    /// <summary>Nome de programa a selecionar ao abrir (argumento --select).</summary>
    public static string? AutoSelectTarget { get; private set; }
    /// <summary>Abre o painel Liberar espaço ao iniciar (argumento --cleanup).</summary>
    public static bool AutoOpenCleanup { get; private set; }

    private async Task RunHeadlessCleanAsync(string folder, string outFile)
    {
        var sb = new System.Text.StringBuilder();
        try
        {
            var cat = new Services.CleanupCategory
            {
                Id = "test", Name = "Pasta de teste", Description = folder,
                Targets = [new Services.CleanTarget(folder, MinAgeHours: 0)]
            };
            var list = new List<Services.CleanupCategory> { cat };
            await Services.CleanupService.AnalyzeAsync(list, CancellationToken.None);
            sb.AppendLine("Antes: " + cat.SizeText);
            var r = await Services.CleanupService.CleanAsync(list, new Progress<string>(s => sb.AppendLine("  > " + s)), CancellationToken.None);
            sb.AppendLine("Resultado: " + Models.Format.Bytes(r.BytesFreed) + " liberados, " + r.FilesDeleted + " apagados, " + r.FilesSkipped + " pulados");
            sb.AppendLine("Status: " + cat.Status);
            await Services.CleanupService.AnalyzeAsync(list, CancellationToken.None);
            sb.AppendLine("Depois: " + cat.SizeText);
        }
        catch (Exception ex) { sb.AppendLine("ERRO: " + ex); }
        File.WriteAllText(outFile, sb.ToString());
        Shutdown(0);
    }

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        DispatcherUnhandledException += OnDispatcherUnhandledException;
        AppDomain.CurrentDomain.UnhandledException += (_, args) =>
            Log.Error("Erro fatal não tratado", args.ExceptionObject as Exception);
        TaskScheduler.UnobservedTaskException += (_, args) =>
        {
            Log.Error("Erro em tarefa assíncrona", args.Exception);
            args.SetObserved();
        };
        Log.Info("LiberaEspaço iniciado.");

        // Modo de linha de comando para diagnóstico: LiberaEspaco.exe --scan "Nome do programa" --out resultado.txt
        // ou --scan-ui "Nome" para abrir a janela já com a varredura desse programa.
        var args = e.Args;
        var uiIdx = Array.FindIndex(args, a => a.Equals("--scan-ui", StringComparison.OrdinalIgnoreCase));
        if (uiIdx >= 0 && uiIdx + 1 < args.Length) AutoScanTarget = args[uiIdx + 1];
        var selIdx = Array.FindIndex(args, a => a.Equals("--select", StringComparison.OrdinalIgnoreCase));
        if (selIdx >= 0 && selIdx + 1 < args.Length) AutoSelectTarget = args[selIdx + 1];
        AutoOpenCleanup = args.Any(a => a.Equals("--cleanup", StringComparison.OrdinalIgnoreCase));

        // Diagnóstico do motor de limpeza numa pasta isolada: --clean-dir "C:\pasta" --out resultado.txt
        var cdIdx = Array.FindIndex(args, a => a.Equals("--clean-dir", StringComparison.OrdinalIgnoreCase));
        if (cdIdx >= 0 && cdIdx + 1 < args.Length)
        {
            var outIdx2 = Array.FindIndex(args, a => a.Equals("--out", StringComparison.OrdinalIgnoreCase));
            var outFile = outIdx2 >= 0 && outIdx2 + 1 < args.Length ? args[outIdx2 + 1] : Path.Combine(Log.LogDirectory, "clean-result.txt");
            ShutdownMode = ShutdownMode.OnExplicitShutdown;
            _ = RunHeadlessCleanAsync(args[cdIdx + 1], outFile);
        }
        var scanIdx = Array.FindIndex(args, a => a.Equals("--scan", StringComparison.OrdinalIgnoreCase));
        if (scanIdx >= 0 && scanIdx + 1 < args.Length)
        {
            var outIdx = Array.FindIndex(args, a => a.Equals("--out", StringComparison.OrdinalIgnoreCase));
            var outFile = outIdx >= 0 && outIdx + 1 < args.Length ? args[outIdx + 1] : Path.Combine(Log.LogDirectory, "scan-result.txt");
            ShutdownMode = ShutdownMode.OnExplicitShutdown;
            _ = RunHeadlessScanAsync(args[scanIdx + 1], outFile);
        }
    }

    private async Task RunHeadlessScanAsync(string appName, string outFile)
    {
        var sb = new System.Text.StringBuilder();
        try
        {
            var apps = await InstalledAppsService.GetProgramsAsync();
            apps.AddRange(await InstalledAppsService.GetStoreAppsAsync());
            sb.AppendLine("Aplicativos encontrados: " + apps.Count);
            var app = apps.FirstOrDefault(a => a.Name.Equals(appName, StringComparison.OrdinalIgnoreCase))
                      ?? apps.FirstOrDefault(a => a.Name.Contains(appName, StringComparison.OrdinalIgnoreCase));
            if (app is null)
            {
                sb.AppendLine("Programa não encontrado: " + appName);
                foreach (var a in apps.OrderBy(a => a.Name)) sb.AppendLine("  - " + a.Name + " | " + a.Publisher + " | " + a.Version + " | " + a.KindText + (a.IsBroken ? " | QUEBRADO" : ""));
            }
            else
            {
                sb.AppendLine("Alvo: " + app.Name + " | " + app.Publisher + " | " + app.Version + " | " + app.InstallLocation + " | " + app.UninstallString);
                var sw = System.Diagnostics.Stopwatch.StartNew();
                var items = await Services.LeftoverScanner.ScanAsync(app, new Progress<string>(s => sb.AppendLine("  > " + s)), CancellationToken.None);
                sb.AppendLine("Resquícios: " + items.Count + " em " + sw.Elapsed.TotalSeconds.ToString("0.0") + "s");
                foreach (var i in items)
                    sb.AppendLine("  [" + i.Confidence + "] " + i.KindText + " | " + i.Display + " | " + i.Reason + (i.SizeBytes > 0 ? " | " + i.SizeText : ""));
            }
        }
        catch (Exception ex) { sb.AppendLine("ERRO: " + ex); }
        File.WriteAllText(outFile, sb.ToString());
        Shutdown(0);
    }

    private void OnDispatcherUnhandledException(object sender, DispatcherUnhandledExceptionEventArgs e)
    {
        Log.Error("Erro não tratado na interface", e.Exception);
        MessageBox.Show(
            "Ocorreu um erro inesperado:\n\n" + e.Exception.Message + "\n\nO detalhe foi gravado no log em:\n" + Log.LogDirectory,
            "LiberaEspaço", MessageBoxButton.OK, MessageBoxImage.Error);
        e.Handled = true;
    }
}

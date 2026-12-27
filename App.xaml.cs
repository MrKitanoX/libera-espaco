using System.Windows;
using System.Windows.Threading;
using LiberaEspaco.Services;
using LiberaEspaco.Views;

namespace LiberaEspaco;

public partial class App : Application
{
    /// <summary>Nome de programa a varrer automaticamente ao abrir (argumento --scan-ui).</summary>
    public static string? AutoScanTarget { get; private set; }
    /// <summary>Nome de programa a selecionar ao abrir (argumento --select).</summary>
    public static string? AutoSelectTarget { get; private set; }
    /// <summary>Página inicial (argumento --page: programas, limpeza, inicializacao, disco, grandes, duplicados, atualizacoes, contexto, backups).</summary>
    public static string? StartPage { get; private set; }
    /// <summary>--no-update-check: não consulta o GitHub ao abrir (testes).</summary>
    public static bool SkipUpdateCheck { get; private set; }
    /// <summary>App aberto pelo usuário. Falso nos modos sem interface e nos testes, que não gravam estado da janela nem perguntam nada.</summary>
    public static bool IsInteractive { get; private set; }
    private static bool _closeApproved;

    private static string? ArgValue(string[] args, string name)
    {
        var i = Array.FindIndex(args, a => a.Equals(name, StringComparison.OrdinalIgnoreCase));
        return i >= 0 && i + 1 < args.Length ? args[i + 1] : null;
    }

    private static bool HasArg(string[] args, string name) => args.Any(a => a.Equals(name, StringComparison.OrdinalIgnoreCase));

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

        var args = e.Args;
        var outFile = ArgValue(args, "--out");
        // --lang e --theme sobrepõem a configuração (usados nos testes)
        L.Init(ArgValue(args, "--lang") ?? SettingsService.Current.Language);
        ThemeService.Apply(ArgValue(args, "--theme") ?? SettingsService.Current.Theme);

        // ---------------- modos sem interface
        if (HasArg(args, "--auto-clean"))
        {
            ShutdownMode = ShutdownMode.OnExplicitShutdown;
            _ = RunHeadless(() => ScheduledCleanup.RunAsync(dryRun: HasArg(args, "--dry-run")), outFile ?? Path.Combine(Log.LogDirectory, "auto-clean-result.txt"));
            return;
        }
        if (HasArg(args, "--disk-check"))
        {
            ShutdownMode = ShutdownMode.OnExplicitShutdown;
            _ = RunHeadless(DiskWatch.RunAsync, outFile ?? Path.Combine(Log.LogDirectory, "disk-check-result.txt"));
            return;
        }
        if (ArgValue(args, "--diag") is { } module)
        {
            ShutdownMode = ShutdownMode.OnExplicitShutdown;
            var idx = Array.FindIndex(args, a => a.Equals("--diag", StringComparison.OrdinalIgnoreCase));
            var rest = args.Skip(idx + 2).TakeWhile(a => !a.Equals("--out", StringComparison.OrdinalIgnoreCase)).ToArray();
            _ = RunHeadless(() => Diagnostics.RunAsync(module, rest), outFile ?? Path.Combine(Log.LogDirectory, "diag-" + module + ".txt"));
            return;
        }
        if (ArgValue(args, "--clean-dir") is { } folder)
        {
            ShutdownMode = ShutdownMode.OnExplicitShutdown;
            _ = RunHeadless(() => HeadlessCleanAsync(folder), outFile ?? Path.Combine(Log.LogDirectory, "clean-result.txt"));
            return;
        }
        if (ArgValue(args, "--scan") is { } scanTarget)
        {
            ShutdownMode = ShutdownMode.OnExplicitShutdown;
            _ = RunHeadless(() => HeadlessScanAsync(scanTarget), outFile ?? Path.Combine(Log.LogDirectory, "scan-result.txt"));
            return;
        }

        // ---------------- interface
        if (!SingleInstance.TryAcquire())
        {
            var page = ArgValue(args, "--page") ?? (HasArg(args, "--cleanup") ? "limpeza" : null);
            var pages = new ViewModels.Navigation().All.Select(p => p.Key).ToList();
            SingleInstance.SignalExisting(page is null ? -1 : pages.IndexOf(page.ToLowerInvariant()));
            Shutdown(0);
            return;
        }
        IsInteractive = true;
        // fim da sessão do Windows ou instalador pedindo para fechar: sem perguntas
        SessionEnding += (_, _) => _closeApproved = true;
        Log.Info("LiberaEspaço iniciado.");
        AutoScanTarget = ArgValue(args, "--scan-ui");
        AutoSelectTarget = ArgValue(args, "--select");
        StartPage = ArgValue(args, "--page") ?? (HasArg(args, "--cleanup") ? "limpeza" : null);
        SkipUpdateCheck = HasArg(args, "--no-update-check");
        UpdateCheckService.FakeCurrentVersion = ArgValue(args, "--fake-version");
        var window = new MainWindow();
        MainWindow = window;
        ShutdownMode = ShutdownMode.OnMainWindowClose;
        window.Show();
    }

    protected override void OnExit(ExitEventArgs e)
    {
        SingleInstance.Release();
        base.OnExit(e);
    }

    /// <summary>Se alguma página está no meio de uma operação, pergunta antes de fechar. True: pode fechar.</summary>
    public static bool ConfirmClose()
    {
        if (!IsInteractive || _closeApproved) return true;
        if (Current?.MainWindow is not { DataContext: ViewModels.ShellViewModel shell } window) return true;
        var work = shell.UnfinishedWork;
        if (work.Count == 0) return true;
        _closeApproved = ConfirmDialog.Show(window, L.T("Fechar o LiberaEspaço?"),
            string.Join("\n", work) + "\n\n" + L.T("Se fechar agora, isso pode ficar pela metade."),
            L.T("Fechar mesmo assim"), danger: true, cancelText: L.T("Continuar aberto"));
        return _closeApproved;
    }

    /// <summary>Fecha e abre de novo (tema e idioma só mudam ao reiniciar). Um processo elevado abre o novo já elevado.</summary>
    public static void Restart()
    {
        try
        {
            var exe = Environment.ProcessPath;
            if (exe is null || !ConfirmClose()) return;
            SingleInstance.Release(); // o novo processo abre antes de este terminar
            System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(exe) { UseShellExecute = false, WorkingDirectory = AppContext.BaseDirectory });
            Current.Shutdown();
        }
        catch (Exception ex)
        {
            Log.Error("Falha ao reiniciar", ex);
            _closeApproved = false;
            SingleInstance.TryAcquire();
        }
    }

    private async Task RunHeadless(Func<Task<string>> work, string outFile)
    {
        string text;
        try { text = await work(); }
        catch (Exception ex) { text = L.T("ERRO: ") + ex; }
        try { File.WriteAllText(outFile, text); } catch (Exception ex) { Log.Error("Falha ao gravar " + outFile, ex); }
        Shutdown(0);
    }

    private static async Task<string> HeadlessCleanAsync(string folder)
    {
        var sb = new System.Text.StringBuilder();
        var cat = new CleanupCategory
        {
            Id = "test", Name = "Pasta de teste", Description = folder,
            Targets = [new CleanTarget(folder, MinAgeHours: 0)]
        };
        var list = new List<CleanupCategory> { cat };
        await CleanupService.AnalyzeAsync(list, CancellationToken.None);
        sb.AppendLine("Antes: " + cat.SizeText);
        var r = await CleanupService.CleanAsync(list, new Progress<string>(s => sb.AppendLine("  > " + s)), CancellationToken.None);
        sb.AppendLine("Resultado: " + Models.Format.Bytes(r.BytesFreed) + " liberados, " + r.FilesDeleted + " apagados, " + r.FilesSkipped + " pulados");
        sb.AppendLine("Status: " + cat.Status);
        await CleanupService.AnalyzeAsync(list, CancellationToken.None);
        sb.AppendLine("Depois: " + cat.SizeText);
        return sb.ToString();
    }

    private static async Task<string> HeadlessScanAsync(string appName)
    {
        var sb = new System.Text.StringBuilder();
        var apps = await InstalledAppsService.GetProgramsAsync();
        apps.AddRange(await InstalledAppsService.GetStoreAppsAsync());
        sb.AppendLine("Aplicativos encontrados: " + apps.Count);
        var app = apps.FirstOrDefault(a => a.Name.Equals(appName, StringComparison.OrdinalIgnoreCase))
                  ?? apps.FirstOrDefault(a => a.Name.Contains(appName, StringComparison.OrdinalIgnoreCase));
        if (app is null)
        {
            sb.AppendLine("Programa não encontrado: " + appName);
            foreach (var a in apps.OrderBy(a => a.Name)) sb.AppendLine("  - " + a.Name + " | " + a.Publisher + " | " + a.Version + " | " + a.KindText + (a.IsBroken ? " | QUEBRADO" : ""));
            return sb.ToString();
        }
        sb.AppendLine("Alvo: " + app.Name + " | " + app.Publisher + " | " + app.Version + " | " + app.InstallLocation + " | " + app.UninstallString);
        var sw = System.Diagnostics.Stopwatch.StartNew();
        var items = await LeftoverScanner.ScanAsync(app, new Progress<string>(s => sb.AppendLine("  > " + s)), CancellationToken.None);
        sb.AppendLine("Resquícios: " + items.Count + " em " + sw.Elapsed.TotalSeconds.ToString("0.0") + "s");
        foreach (var i in items)
            sb.AppendLine("  [" + i.Confidence + "] " + i.KindText + " | " + i.Display + " | " + i.Reason + (i.SizeBytes > 0 ? " | " + i.SizeText : ""));
        return sb.ToString();
    }

    private bool _showingError;

    private void OnDispatcherUnhandledException(object sender, DispatcherUnhandledExceptionEventArgs e)
    {
        Log.Error("Erro não tratado na interface", e.Exception);
        e.Handled = true;
        if (!IsInteractive || _showingError) return; // um erro repetido (de desenho, por exemplo) não empilha avisos
        _showingError = true;
        try
        {
            MessageBox.Show(L.F("Ocorreu um erro inesperado:\n\n{0}\n\nO detalhe foi gravado no log em:\n{1}", e.Exception.Message, Log.LogDirectory),
                "LiberaEspaço", MessageBoxButton.OK, MessageBoxImage.Error);
        }
        finally { _showingError = false; }
    }
}

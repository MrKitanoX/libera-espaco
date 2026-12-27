using System.Collections.ObjectModel;
using LiberaEspaco.Infrastructure;
using LiberaEspaco.Services;
using LiberaEspaco.Views;

namespace LiberaEspaco.ViewModels;

public sealed class ExclusionRow
{
    public string Path { get; init; } = "";
    public string SourceText { get; init; } = "";
    public string AddedText { get; init; } = "";
}

public sealed class SettingsViewModel : ObservableObject
{
    private readonly ShellViewModel _shell;
    private bool _loading;

    public SettingsViewModel(ShellViewModel shell)
    {
        _shell = shell;
        Themes =
        [
            new("system", L.T("Seguir o Windows")),
            new("dark", L.T("Escuro")),
            new("light", L.T("Claro")),
        ];
        Languages =
        [
            new("system", L.T("Seguir o Windows")),
            new("pt", L.T("Português (Brasil)")),
            new("en", "English"),
        ];
        RemoveExclusionCommand = new RelayCommand(p => RemoveExclusion(p as ExclusionRow), p => p is ExclusionRow);
        AddFolderExclusionCommand = new RelayCommand(AddFolderExclusion);
        ClearExclusionsCommand = new RelayCommand(ClearExclusions, () => Exclusions.Count > 0);
        RestoreWarningsCommand = new RelayCommand(RestoreWarnings, () => SuppressedCount > 0);
        CheckNowCommand = new RelayCommand(() => _ = _shell.CheckForUpdateAsync(manual: true), () => !_shell.IsCheckingUpdate);
        OpenDataFolderCommand = new RelayCommand(() => { Directory.CreateDirectory(Log.DataRoot); ProcessUtil.OpenFolder(Log.DataRoot); });
        ExclusionService.Changed += () => Ui(Refresh);
        Refresh();
    }

    private static void Ui(Action a)
    {
        var d = System.Windows.Application.Current?.Dispatcher;
        if (d is null || d.CheckAccess()) a(); else d.BeginInvoke(a);
    }

    public List<KeyValuePair<string, string>> Themes { get; }
    public List<KeyValuePair<string, string>> Languages { get; }

    private KeyValuePair<string, string> _theme;
    public KeyValuePair<string, string> Theme
    {
        get => _theme;
        set
        {
            if (!Set(ref _theme, value) || _loading) return;
            SettingsService.Current.Theme = value.Key;
            SettingsService.Save();
            OfferRestart(ThemeService.Resolve(value.Key) != ThemeService.IsLight, "tema");
        }
    }

    private KeyValuePair<string, string> _language;
    public KeyValuePair<string, string> Language
    {
        get => _language;
        set
        {
            if (!Set(ref _language, value) || _loading) return;
            SettingsService.Current.Language = value.Key;
            SettingsService.Save();
            var resolved = value.Key switch { "pt" => "pt", "en" => "en", _ => System.Globalization.CultureInfo.CurrentUICulture.TwoLetterISOLanguageName == "pt" ? "pt" : "en" };
            OfferRestart(resolved != L.Language, "idioma");
        }
    }

    private static void OfferRestart(bool changed, string what)
    {
        if (!changed) return;
        if (ConfirmDialog.Ask("settings.restart", L.T("Reiniciar o LiberaEspaço"),
                L.F("O novo {0} é aplicado quando o LiberaEspaço abre de novo. Reiniciar agora?", L.T(what)) + "\n\n" +
                L.T("Tarefas em andamento (varreduras, limpezas) serão interrompidas."),
                L.T("Reiniciar agora"), cancelText: L.T("Depois")))
            App.Restart();
    }

    public bool CheckForUpdates
    {
        get => SettingsService.Current.CheckForUpdates;
        set { SettingsService.Current.CheckForUpdates = value; SettingsService.Save(); OnPropertyChanged(); }
    }

    public bool NotifyAutoClean
    {
        get => SettingsService.Current.NotifyAutoClean;
        set { SettingsService.Current.NotifyAutoClean = value; SettingsService.Save(); OnPropertyChanged(); }
    }

    public bool TrayIcon
    {
        get => SettingsService.Current.TrayIcon;
        set { SettingsService.Current.TrayIcon = value; SettingsService.Save(); App.UpdateTray(); OnPropertyChanged(); }
    }

    public string LastCheckText
    {
        get
        {
            var s = SettingsService.Current;
            var text = s.LastUpdateCheck is { } d ? L.F("Última verificação: {0}.", d.ToString("g")) : L.T("Ainda não verificou.");
            return L.F("Versão instalada: {0}.", UpdateCheckService.CurrentVersion) + " " + text +
                   (s.SkippedVersion.Length > 0 ? " " + L.F("Versão {0} ignorada a seu pedido.", s.SkippedVersion) : "");
        }
    }

    public ObservableCollection<ExclusionRow> Exclusions { get; } = [];

    public bool HasExclusions => Exclusions.Count > 0;
    public string ExclusionsSummary => Exclusions.Count == 0
        ? L.T("Nenhuma exceção. Use \"Nunca sugerir\" nas listas ou adicione uma pasta.")
        : L.P(Exclusions.Count, "{0} item nunca é sugerido nas varreduras.", "{0} itens nunca são sugeridos nas varreduras.");

    public int SuppressedCount => SettingsService.Current.SuppressedConfirmations.Count;
    public string WarningsText => SuppressedCount == 0
        ? L.T("Todos os avisos de confirmação estão ativos.")
        : L.P(SuppressedCount, "{0} aviso de confirmação está desativado (você marcou \"Não mostrar este aviso novamente\").",
                               "{0} avisos de confirmação estão desativados (você marcou \"Não mostrar este aviso novamente\").");

    public string DataFolder => Log.DataRoot;

    public RelayCommand RemoveExclusionCommand { get; }
    public RelayCommand AddFolderExclusionCommand { get; }
    public RelayCommand ClearExclusionsCommand { get; }
    public RelayCommand RestoreWarningsCommand { get; }
    public RelayCommand CheckNowCommand { get; }
    public RelayCommand OpenDataFolderCommand { get; }

    public void Refresh()
    {
        _loading = true;
        var s = SettingsService.Current;
        Theme = Themes.FirstOrDefault(t => t.Key == s.Theme, Themes[0]);
        Language = Languages.FirstOrDefault(t => t.Key == s.Language, Languages[0]);
        _loading = false;

        Exclusions.Clear();
        foreach (var e in ExclusionService.List().OrderBy(e => e.Path, StringComparer.OrdinalIgnoreCase))
            Exclusions.Add(new ExclusionRow { Path = e.Path, SourceText = L.T(ExclusionService.SourceText(e.Source)), AddedText = e.Added.ToString("d") });
        OnPropertyChanged(nameof(ExclusionsSummary));
        OnPropertyChanged(nameof(HasExclusions));
        OnPropertyChanged(nameof(SuppressedCount));
        OnPropertyChanged(nameof(WarningsText));
        OnPropertyChanged(nameof(LastCheckText));
        OnPropertyChanged(nameof(CheckForUpdates));
        OnPropertyChanged(nameof(NotifyAutoClean));
        OnPropertyChanged(nameof(TrayIcon));
        RelayCommand.Refresh();
    }

    private void RemoveExclusion(ExclusionRow? row)
    {
        if (row is null) return;
        if (!ConfirmDialog.Ask("settings.exclusion-remove", L.T("Remover exceção"),
                L.F("Voltar a sugerir \"{0}\" nas varreduras?", row.Path) + "\n\n" +
                L.T("O item não é apagado agora: ele só volta a aparecer nas listas quando se encaixar nos critérios."), L.T("Remover exceção"))) return;
        ExclusionService.Remove(row.Path);
        AppStatus.Set(L.T("Exceção removida."));
    }

    private void AddFolderExclusion()
    {
        var dlg = new Microsoft.Win32.OpenFolderDialog { Title = L.T("Escolha a pasta que nunca deve ser sugerida"), Multiselect = false };
        if (dlg.ShowDialog(System.Windows.Application.Current?.MainWindow) != true) return;
        var path = dlg.FolderName;
        if (ExclusionService.IsExcluded(path)) { AppStatus.Set(L.T("Essa pasta já está nas exceções.")); return; }
        if (!ConfirmDialog.Ask("exclusions.add", L.T("Nunca sugerir"),
                L.F("O LiberaEspaço nunca mais vai sugerir \"{0}\", nem nada dentro dela, para remoção ou limpeza.", path) + "\n\n" +
                L.T("Dá para desfazer em Configurações > Exceções."), L.T("Nunca sugerir"))) return;
        ExclusionService.Add(path, "manual");
        AppStatus.Set(L.T("Exceção adicionada."));
    }

    private void ClearExclusions()
    {
        if (!ConfirmDialog.Ask("settings.exclusion-clear", L.T("Limpar exceções"),
                L.P(Exclusions.Count, "Remover {0} exceção? O item volta a ser sugerido nas varreduras.", "Remover as {0} exceções? Os itens voltam a ser sugeridos nas varreduras."),
                L.T("Limpar exceções"), danger: true)) return;
        ExclusionService.Clear();
        AppStatus.Set(L.T("Exceções removidas."));
    }

    private void RestoreWarnings()
    {
        if (!ConfirmDialog.Ask("settings.restore-warnings", L.T("Restaurar avisos"),
                L.T("Todos os avisos de confirmação voltam a aparecer antes de cada ação."), L.T("Restaurar avisos"))) return;
        SettingsService.Current.SuppressedConfirmations.Clear();
        SettingsService.Save();
        Refresh();
        AppStatus.Set(L.T("Avisos de confirmação restaurados."));
    }
}

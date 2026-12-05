using System.Reflection;
using System.Runtime.InteropServices;
using LiberaEspaco.Infrastructure;
using LiberaEspaco.Services;

namespace LiberaEspaco.ViewModels;

public sealed class AboutFeature
{
    public string Glyph { get; init; } = "";
    public string Title { get; init; } = "";
    public string Text { get; init; } = "";
}

public sealed class AboutViewModel : ObservableObject
{
    public const string Author = "MrKitanoX";
    public const string RepoUrl = "https://github.com/MrKitanoX/libera-espaco";

    public AboutViewModel()
    {
        OpenRepoCommand = new RelayCommand(() => ProcessUtil.OpenUrl(RepoUrl));
        OpenReleasesCommand = new RelayCommand(() => ProcessUtil.OpenUrl(RepoUrl + "/releases"));
        OpenIssuesCommand = new RelayCommand(() => ProcessUtil.OpenUrl(RepoUrl + "/issues"));
        OpenLicenseCommand = new RelayCommand(() => ProcessUtil.OpenUrl(RepoUrl + "/blob/main/LICENSE"));
        OpenAuthorCommand = new RelayCommand(() => ProcessUtil.OpenUrl("https://github.com/" + Author));
        OpenDataFolderCommand = new RelayCommand(() => { Directory.CreateDirectory(Log.DataRoot); ProcessUtil.OpenFolder(Log.DataRoot); });
        OpenLogCommand = new RelayCommand(() => { Directory.CreateDirectory(Log.LogDirectory); ProcessUtil.OpenFolder(Log.LogDirectory); });
    }

    public string Version
    {
        get
        {
            var asm = Assembly.GetExecutingAssembly();
            var info = asm.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion ?? asm.GetName().Version?.ToString() ?? "";
            var plus = info.IndexOf('+');
            return plus > 0 ? info[..plus] : info; // tira o hash do commit que o SDK acrescenta
        }
    }

    public string VersionText => L.T("Versão ") + Version;

    public string BuildDate
    {
        get
        {
            try
            {
                var exe = Environment.ProcessPath;
                return exe is not null && File.Exists(exe) ? File.GetLastWriteTime(exe).ToString("dd/MM/yyyy") : "";
            }
            catch { return ""; }
        }
    }

    public string Copyright => "© " + DateTime.Now.Year + " " + Author + L.T(". Distribuído sob a licença GPL-2.0.");

    public string RuntimeText => RuntimeInformation.FrameworkDescription + " (" + RuntimeInformation.ProcessArchitecture.ToString().ToLowerInvariant() + ")";
    public string WindowsText
    {
        get
        {
            var v = Environment.OSVersion.Version;
            return (v.Build >= 22000 ? L.T("Windows 11") : L.T("Windows 10")) + L.T(" (compilação ") + v.Build + ")";
        }
    }
    public string ModeText => Log.IsPortable ? "Portable: dados em .\\data ao lado do programa" : "Instalado: dados em %LOCALAPPDATA%\\LiberaEspaco";
    public string ElevationText => MainViewModel.IsElevated ? L.T("Executando como administrador") : L.T("Sem privilégios de administrador");
    public string DataFolder => Log.DataRoot;

    public IReadOnlyList<AboutFeature> Features { get; } =
    [
        new() { Glyph = "", Title = L.T("Desinstalação completa"), Text = L.T("Roda o desinstalador oficial e procura o que ficou em pastas, AppData, registro, serviços, tarefas e PATH.") },
        new() { Glyph = "", Title = "Sobras antigas", Text = L.T("Encontra pastas de programas já desinstalados e atalhos quebrados.") },
        new() { Glyph = "", Title = L.T("Liberar espaço"), Text = L.T("Temporários, caches, privacidade dos navegadores e componentes do Windows, com limpeza agendada.") },
        new() { Glyph = "", Title = "Disco, arquivos grandes e duplicados", Text = L.T("Mostra o que ocupa espaço e encontra arquivos esquecidos ou repetidos.") },
        new() { Glyph = "", Title = L.T("Inicialização"), Text = "Controla o que abre com o Windows, do mesmo jeito que o Gerenciador de Tarefas." },
        new() { Glyph = "", Title = L.T("Atualizações"), Text = "Atualiza seus programas pelo winget, o gerenciador oficial da Microsoft." },
        new() { Glyph = "", Title = L.T("Menu e extensões"), Text = L.T("Organiza o menu do botão direito e revisa as extensões dos navegadores.") },
        new() { Glyph = "", Title = "Backups", Text = L.T("Tudo que é removido vai para a Lixeira ou ganha backup, e pode ser restaurado.") },
    ];

    public IReadOnlyList<string> Principles { get; } =
    [
        L.T("Sem anúncios, sem telemetria e sem coleta de dados: nenhuma informação sua sai do computador. A única conexão automática é a consulta de nova versão no GitHub, que pode ser desligada em Configurações."),
        L.T("Nunca remove o que pertence a outro programa instalado."),
        L.T("Itens de confiança baixa vêm desmarcados: você sempre revisa antes."),
        L.T("Código aberto: qualquer pessoa pode conferir o que o programa faz."),
    ];

    public RelayCommand OpenRepoCommand { get; }
    public RelayCommand OpenReleasesCommand { get; }
    public RelayCommand OpenIssuesCommand { get; }
    public RelayCommand OpenLicenseCommand { get; }
    public RelayCommand OpenAuthorCommand { get; }
    public RelayCommand OpenDataFolderCommand { get; }
    public RelayCommand OpenLogCommand { get; }
}

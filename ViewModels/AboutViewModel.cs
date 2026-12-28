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
    public string ModeText => Log.IsPortable ? L.T("Portátil") : L.T("Instalado");
    public string ElevationText => MainViewModel.IsElevated ? L.T("Administrador") : L.T("Usuário comum");
    public string DataFolder => Log.DataRoot;

    public IReadOnlyList<AboutFeature> Features { get; } =
    [
        new() { Glyph = "\uE71D", Title = L.T("Programas"), Text = L.T("Desinstala um ou vários e procura o que ficou em pastas, registro, serviços e tarefas.") },
        new() { Glyph = "\uEA99", Title = L.T("Liberar espaço"), Text = L.T("Apaga temporários e caches, na hora ou com limpeza agendada.") },
        new() { Glyph = "\uE7C1", Title = L.T("Sobras antigas"), Text = L.T("Encontra pastas de programas já desinstalados e atalhos quebrados.") },
        new() { Glyph = "\uE950", Title = L.T("Drivers antigos"), Text = L.T("Lista versões antigas de drivers que o Windows ainda guarda.") },
        new() { Glyph = "\uEB05", Title = L.T("Disco e arquivos"), Text = L.T("Mostra o que ocupa espaço e acha arquivos grandes ou repetidos.") },
        new() { Glyph = "\uEB9F", Title = L.T("Fotos parecidas"), Text = L.T("Acha a mesma foto em tamanhos diferentes e fotos em sequência.") },
        new() { Glyph = "\uE8DE", Title = L.T("Mover de disco"), Text = L.T("Leva programas e jogos para outro disco sem parar de funcionar.") },
        new() { Glyph = "\uE977", Title = L.T("Meu computador"), Text = L.T("Reúne processador, memória, placa de vídeo e Windows em um só lugar.") },
        new() { Glyph = "\uEDA2", Title = L.T("Saúde dos discos"), Text = L.T("Mostra o estado de cada disco e testa a velocidade de leitura e gravação.") },
        new() { Glyph = "\uE774", Title = L.T("Internet"), Text = L.T("Testa a velocidade, acha onde a conexão falha e troca o servidor DNS.") },
        new() { Glyph = "\uE7E8", Title = L.T("Inicialização"), Text = L.T("Controla o que abre junto com o Windows.") },
        new() { Glyph = "\uE895", Title = L.T("Atualizações"), Text = L.T("Atualiza seus programas pelo winget, da Microsoft.") },
        new() { Glyph = "\uEA86", Title = L.T("Menu e extensões"), Text = L.T("Organiza o menu do botão direito e revisa extensões dos navegadores.") },
        new() { Glyph = "\uE90F", Title = L.T("Reparo do Windows"), Text = L.T("Reúne as ferramentas do próprio Windows para verificar e corrigir o sistema.") },
    ];

    public IReadOnlyList<string> Principles { get; } =
    [
        L.T("Sem anúncios, sem telemetria e sem coleta de dados."),
        L.T("Só usa a internet em três casos: consultar nova versão no GitHub (dá para desligar em Configurações), procurar e baixar atualizações pelo winget na página Atualizações, e, só quando você clica, testar a velocidade (Cloudflare ou LibreSpeed), diagnosticar a conexão e comparar servidores DNS."),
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

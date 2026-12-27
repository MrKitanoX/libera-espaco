using LiberaEspaco.Infrastructure;

namespace LiberaEspaco.ViewModels;

/// <summary>Uma página do menu lateral.</summary>
public sealed class NavItem(string key, string title, string glyph, string keywords = "") : ObservableObject
{
    public string Key { get; } = key;
    /// <summary>Título já traduzido.</summary>
    public string Title { get; } = L.T(title);
    /// <summary>Título em português, usado como nome de automação estável.</summary>
    public string AutomationName { get; } = title;
    public string Glyph { get; } = glyph;
    /// <summary>Palavras extras para a busca (português e inglês).</summary>
    public string Keywords { get; } = keywords;

    private bool _isCurrent;
    public bool IsCurrent { get => _isCurrent; set => Set(ref _isCurrent, value); }
}

public sealed record NavGroup(string Title, IReadOnlyList<NavItem> Items)
{
    public bool HasTitle => Title.Length > 0;
}

/// <summary>Menu lateral: grupos de cima e itens fixos do rodapé.</summary>
public sealed class Navigation
{
    public IReadOnlyList<NavGroup> Groups { get; } =
    [
        new("", [new("inicio", "Início", "\uE80F", "home painel dashboard")]),
        new(L.T("LIMPAR"),
        [
            new("limpeza", "Liberar espaço", "\uEA99", "limpeza temporarios cache lixeira clean temp"),
            new("programas", "Programas", "\uE71D", "desinstalar remover uninstall apps"),
            new("sobras", "Sobras antigas", "\uE7C1", "residuos leftovers"),
            new("drivers", "Drivers antigos", "\uE950", "driver store pnputil"),
        ]),
        new(L.T("ARQUIVOS"),
        [
            new("disco", "Analisador de disco", "\uEB05", "espaco pastas treemap analyzer"),
            new("grandes", "Arquivos grandes", "\uE8B7", "large files"),
            new("duplicados", "Duplicados", "\uE8C8", "duplicates repetidos"),
        ]),
        new(L.T("COMPUTADOR"),
        [
            new("sistema", "Meu computador", "\uE977", "hardware cpu gpu memoria specs system"),
            new("saude", "Saúde dos discos", "\uEDA2", "smart ssd nvme hd health temperatura velocidade"),
            new("internet", "Internet", "\uE774", "velocidade speed test ping download upload rede"),
        ]),
        new(L.T("OTIMIZAR"),
        [
            new("inicializacao", "Inicialização", "\uE7E8", "startup boot servicos"),
            new("atualizacoes", "Atualizações", "\uE895", "updates winget"),
            new("contexto", "Menu e extensões", "\uEA86", "botao direito context menu extensions navegador"),
            new("reparo", "Reparo do Windows", "\uE90F", "sfc dism dns chkdsk repair corrigir"),
        ]),
    ];

    public IReadOnlyList<NavItem> Footer { get; } =
    [
        new("backups", "Backups", "\uE81C", "restaurar restore"),
        new("configuracoes", "Configurações", "\uE713", "settings tema idioma theme language"),
        new("sobre", "Sobre", "\uE946", "about versao licenca"),
    ];

    public IEnumerable<NavItem> All => Groups.SelectMany(g => g.Items).Concat(Footer);

    public void SetCurrent(string key)
    {
        foreach (var i in All) i.IsCurrent = i.Key == key;
    }
}

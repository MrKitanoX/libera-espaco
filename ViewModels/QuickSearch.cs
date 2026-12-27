using System.Globalization;
using System.Text;
using LiberaEspaco.Infrastructure;

namespace LiberaEspaco.ViewModels;

/// <summary>Filtro da busca rápida: ignora acentos e maiúsculas e exige que todas as palavras digitadas combinem.</summary>
public static class PageFilter
{
    public static string Normalize(string text)
    {
        var sb = new StringBuilder(text.Length);
        foreach (var c in text.Normalize(NormalizationForm.FormD))
        {
            if (CharUnicodeInfo.GetUnicodeCategory(c) == UnicodeCategory.NonSpacingMark) continue;
            sb.Append(char.IsLetterOrDigit(c) ? char.ToLowerInvariant(c) : ' ');
        }
        return sb.ToString();
    }

    /// <summary>Melhores primeiro; no empate, a ordem do menu. Busca vazia devolve tudo.</summary>
    public static List<NavItem> Filter(IEnumerable<NavItem> items, string? query)
    {
        var words = Normalize(query ?? "").Split(' ', StringSplitOptions.RemoveEmptyEntries);
        return items.Select(i => (Item: i, Score: Score(i, words))).Where(x => x.Score >= 0)
            .OrderBy(x => x.Score).Select(x => x.Item).ToList();
    }

    /// <summary>-1 se alguma palavra não combina; quanto menor, melhor.</summary>
    private static int Score(NavItem item, string[] words)
    {
        var title = " " + Normalize(item.Title);
        var extra = " " + Normalize(item.AutomationName + " " + item.Keywords);
        var total = 0;
        foreach (var w in words)
        {
            var s = title.StartsWith(" " + w, StringComparison.Ordinal) ? 0
                : title.Contains(" " + w, StringComparison.Ordinal) ? 1
                : extra.Contains(" " + w, StringComparison.Ordinal) ? 2
                : w.Length > 2 && title.Contains(w, StringComparison.Ordinal) ? 3
                : w.Length > 2 && extra.Contains(w, StringComparison.Ordinal) ? 4 : -1;
            if (s < 0) return -1;
            total += s;
        }
        return total;
    }
}

/// <summary>Caixa de busca rápida (Ctrl+K).</summary>
public sealed class QuickSearchViewModel : ObservableObject
{
    private readonly IReadOnlyList<NavItem> _pages;
    private readonly Action<string> _open;

    public QuickSearchViewModel(IEnumerable<NavItem> pages, Action<string> open)
    {
        _pages = pages.ToList();
        _open = open;
        OpenCommand = new RelayCommand(Show);
        CloseCommand = new RelayCommand(() => IsOpen = false);
    }

    public RelayCommand OpenCommand { get; }
    public RelayCommand CloseCommand { get; }

    private bool _isOpen;
    public bool IsOpen { get => _isOpen; private set => Set(ref _isOpen, value); }

    private string _query = "";
    public string Query { get => _query; set { if (Set(ref _query, value)) Refresh(); } }

    private IReadOnlyList<NavItem> _results = [];
    public IReadOnlyList<NavItem> Results { get => _results; private set { if (Set(ref _results, value)) OnPropertyChanged(nameof(IsEmpty)); } }
    public bool IsEmpty => Results.Count == 0;

    private NavItem? _selected;
    public NavItem? Selected { get => _selected; set => Set(ref _selected, value); }

    public void Show()
    {
        Query = "";
        Refresh();
        IsOpen = true;
    }

    private void Refresh()
    {
        Results = PageFilter.Filter(_pages, Query);
        Selected = Results.FirstOrDefault();
    }

    /// <summary>Setas para cima e para baixo; dá a volta nas pontas.</summary>
    public void Move(int step)
    {
        if (Results.Count == 0) return;
        var i = Selected is null ? -1 : Results.ToList().IndexOf(Selected);
        Selected = Results[((i + step) % Results.Count + Results.Count) % Results.Count];
    }

    public void Accept(NavItem? item = null)
    {
        item ??= Selected;
        if (item is null) return;
        IsOpen = false;
        _open(item.Key);
    }
}

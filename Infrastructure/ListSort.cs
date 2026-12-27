using System.Collections;
using System.ComponentModel;
using System.Windows.Data;
using LiberaEspaco.Services;

namespace LiberaEspaco.Infrastructure;

/// <summary>Uma forma de ordenar. Sem chave, vale a ordem original da lista.</summary>
public sealed class SortOption
{
    public string Text { get; private init; } = "";
    internal Func<object, IComparable?>? Key { get; private init; }
    /// <summary>Sentido ao escolher esta opção (tamanhos e datas começam do maior).</summary>
    internal bool StartsDescending { get; private init; }
    /// <summary>A chave é do grupo inteiro: ordena os grupos, e não os itens dentro de cada um.</summary>
    internal bool OrdersGroups { get; private init; }

    public static SortOption Original(string text) => new() { Text = text };
    public static SortOption By<T>(string text, Func<T, IComparable?> key, bool descending = false, bool groups = false) where T : class
        => new() { Text = text, Key = o => key((T)o), StartsDescending = descending, OrdersGroups = groups };
    public override string ToString() => Text;
}

/// <summary>
/// Ordenação escolhida pelo usuário numa lista. Valores desconhecidos (null) ficam sempre no fim, nos dois sentidos,
/// e os grupos da lista não se misturam.
/// </summary>
public sealed class ListSort : ObservableObject
{
    private readonly ListCollectionView _view;
    private readonly Func<object, object>? _group;
    private readonly Func<object, string> _name;

    /// <param name="group">Grupo do item; a ordem dos grupos é a da lista original.</param>
    /// <param name="name">Desempate.</param>
    public ListSort(ICollectionView view, Func<object, object>? group, Func<object, string> name, params SortOption[] options)
    {
        _view = (ListCollectionView)view;
        _group = group;
        _name = name;
        Options = options;
        _selected = options[0];
        _descending = _selected.StartsDescending;
        ToggleCommand = new RelayCommand(() => Descending = !Descending, () => CanToggle);
        Apply();
    }

    public IReadOnlyList<SortOption> Options { get; }
    public RelayCommand ToggleCommand { get; }

    private SortOption _selected;
    public SortOption Selected
    {
        get => _selected;
        set
        {
            if (value is null || !Set(ref _selected, value)) return;
            _descending = value.StartsDescending;
            DirectionChanged();
        }
    }

    private bool _descending;
    public bool Descending { get => _descending; set { if (Set(ref _descending, value)) DirectionChanged(); } }

    public bool CanToggle => Selected.Key is not null;
    public string DirectionGlyph => Descending ? "\uE74B" : "\uE74A";
    public string DirectionText => Descending ? L.T("Ordem decrescente. Clique para inverter.") : L.T("Ordem crescente. Clique para inverter.");

    private void DirectionChanged()
    {
        OnPropertyChanged(nameof(Descending));
        OnPropertyChanged(nameof(CanToggle));
        OnPropertyChanged(nameof(DirectionGlyph));
        OnPropertyChanged(nameof(DirectionText));
        Apply();
        RelayCommand.Refresh();
    }

    /// <summary>Reordena. Chamar também depois de recarregar a lista ou de mudar os valores usados na ordem.</summary>
    public void Apply()
    {
        if (Selected.Key is null) { if (_view.CustomSort is not null) _view.CustomSort = null; return; }
        _view.CustomSort = new Comparer(this);
    }

    private sealed class Comparer : IComparer
    {
        private readonly ListSort _owner;
        private readonly SortOption _option;
        private readonly int _sign;
        private readonly Dictionary<object, int> _ranks = [];

        public Comparer(ListSort owner)
        {
            _owner = owner;
            _option = owner.Selected;
            _sign = owner.Descending ? -1 : 1;
            if (owner._group is not null) foreach (var item in owner._view.SourceCollection) Rank(item);
        }

        private int Rank(object item)
        {
            var group = _owner._group!(item);
            if (!_ranks.TryGetValue(group, out var rank)) _ranks[group] = rank = _ranks.Count;
            return rank;
        }

        public int Compare(object? x, object? y)
        {
            if (ReferenceEquals(x, y) || x is null || y is null) return 0;
            var byKey = Keys(_option.Key!(x), _option.Key(y));
            var byGroup = _owner._group is null ? 0 : Rank(x).CompareTo(Rank(y));
            var c = _option.OrdersGroups ? (byKey != 0 ? byKey : byGroup) : (byGroup != 0 ? byGroup : byKey);
            return c != 0 ? c : string.Compare(_owner._name(x), _owner._name(y), StringComparison.CurrentCultureIgnoreCase);
        }

        private int Keys(IComparable? a, IComparable? b)
        {
            if (a is null || b is null) return a is null ? (b is null ? 0 : 1) : -1;
            return _sign * (a is string s && b is string t ? string.Compare(s, t, StringComparison.CurrentCultureIgnoreCase) : a.CompareTo(b));
        }
    }
}

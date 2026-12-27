using System.Collections.ObjectModel;
using System.Windows.Data;
using LiberaEspaco.Infrastructure;
using LiberaEspaco.Services;
using LiberaEspaco.ViewModels;
using Xunit;

namespace LiberaEspaco.Tests;

public class ListSortTests
{
    private sealed record Row(string Group, string Name, long? Size);

    private static readonly Row[] Rows = [new("z", "b", 10), new("a", "c", null), new("z", "a", 30), new("a", "d", 5), new("a", "e", 90)];

    private static (ObservableCollection<Row> Items, ListSort Sort, Func<string> Order) Make(bool grouped)
    {
        var items = new ObservableCollection<Row>(Rows);
        var view = CollectionViewSource.GetDefaultView(items);
        var sort = new ListSort(view, grouped ? o => ((Row)o).Group : null, o => ((Row)o).Name,
            SortOption.Original("original"),
            SortOption.By<Row>("tamanho", r => r.Size, descending: true),
            SortOption.By<Row>("nome", r => r.Name),
            SortOption.By<Row>("maior do grupo", r => r.Group == "a" ? 90 : 30, descending: true, groups: true));
        return (items, sort, () => string.Concat(view.Cast<Row>().Select(r => r.Name)));
    }

    [Fact]
    public void Sem_grupos_ordena_nos_dois_sentidos_e_deixa_o_desconhecido_no_fim()
    {
        var (_, sort, order) = Make(false);
        Assert.Equal("bcade", order());
        Assert.False(sort.CanToggle);
        sort.Selected = sort.Options[1];
        Assert.True(sort.Descending);
        Assert.Equal("eabdc", order());
        sort.ToggleCommand.Execute(null);
        Assert.Equal("dbaec", order());
        sort.Selected = sort.Options[0];
        Assert.Equal("bcade", order());
    }

    [Fact]
    public void Com_grupos_mantem_cada_grupo_junto_na_ordem_original()
    {
        var (items, sort, order) = Make(true);
        sort.Selected = sort.Options[2];
        Assert.Equal("abcde", order());
        sort.Descending = true;
        Assert.Equal("baedc", order());
        items.Add(new("z", "f", 1));
        Assert.Equal("fbaedc", order());
        sort.Selected = sort.Options[3];
        Assert.Equal("cdeabf", order());
    }

    [Fact]
    public void Cartao_do_disco_so_mostra_o_que_foi_informado()
    {
        var d = new DiskHealth { Model = "X", Kind = DiskKind.SataSsd, PowerOnHours = 24_398, BytesWritten = 1000L << 30, PowerCycles = 100, MediaErrors = 0 };
        var facts = DiskCard.BuildFacts(d);
        Assert.Equal(4, facts.Count);
        Assert.All(facts, f => Assert.NotEmpty(f.Value));
        var card = new DiskCard(d, new DiskSpace(200, 50, ""));
        Assert.Equal(75, card.SpaceValue);
        Assert.NotEmpty(card.MissingText);
        Assert.True(double.IsNaN(card.LifeValue));
        Assert.Empty(DiskCard.BuildFacts(new DiskHealth()));
        Assert.Empty(DiskCard.BuildChecks(new DiskHealth()));
        Assert.False(new DiskCard(new DiskHealth()).ShowRings);
    }
}

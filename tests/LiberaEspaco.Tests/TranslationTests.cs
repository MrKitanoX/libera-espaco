using System.Text.RegularExpressions;
using Xunit;

namespace LiberaEspaco.Tests;

public class TranslationTests
{
    private static readonly IReadOnlyDictionary<string, string> En = L.LoadEnglishDictionary();
    private static readonly Regex Placeholder = new(@"\{\d+[^}]*\}");

    [Fact]
    public void Dicionario_ingles_carrega_do_recurso_embutido()
    {
        Assert.True(En.Count > 500, "en.json embutido tem só " + En.Count + " traduções");
        Assert.Equal("Cancel", En["Cancelar"]);
    }

    [Fact]
    public void Traducoes_mantem_os_marcadores_de_formato()
    {
        var wrong = En.Where(kv =>
                !Placeholder.Matches(kv.Key).Select(m => m.Value).Order().SequenceEqual(Placeholder.Matches(kv.Value).Select(m => m.Value).Order()))
            .Select(kv => kv.Key).ToList();
        Assert.True(wrong.Count == 0, "Marcadores diferentes em: " + string.Join(" | ", wrong));
    }

    [Fact]
    public void Traducoes_formatam_sem_erro()
    {
        foreach (var (pt, en) in En.Where(kv => Placeholder.IsMatch(kv.Key)))
        {
            var n = Placeholder.Matches(pt).Select(m => int.Parse(Regex.Match(m.Value, @"\d+").Value)).Max() + 1;
            var args = Enumerable.Range(0, n).Select(i => (object)i).ToArray();
            var ex = Record.Exception(() => string.Format(en, args));
            Assert.True(ex is null, "string.Format falha em: " + en);
        }
    }

    [Fact]
    public void Traducoes_mantem_espacos_nas_pontas()
    {
        // frases montadas por concatenação ("Restaurar " + n + " itens") dependem dos espaços das pontas
        var wrong = En.Where(kv => kv.Key.StartsWith(' ') != kv.Value.StartsWith(' ') || kv.Key.EndsWith(' ') != kv.Value.EndsWith(' '))
            .Select(kv => kv.Key).ToList();
        Assert.True(wrong.Count == 0, "Espaço nas pontas diferente em: " + string.Join(" | ", wrong.Select(k => "\"" + k + "\"")));
    }

    [Fact]
    public void Traducoes_mantem_quebras_de_linha_nas_pontas()
    {
        var wrong = En.Where(kv => kv.Key.StartsWith('\n') != kv.Value.StartsWith('\n') || kv.Key.EndsWith('\n') != kv.Value.EndsWith('\n'))
            .Select(kv => kv.Key).ToList();
        Assert.True(wrong.Count == 0, "Quebra de linha nas pontas diferente em: " + string.Join(" | ", wrong));
    }

    [Fact]
    public void Status_concluidos_continuam_reconheciveis()
    {
        // LeftoverItem.IsDone compara com estes textos traduzidos
        Assert.Equal("Removed", En["Removido"]);
        Assert.StartsWith(En["Agendado"], En["Agendado para a reinicialização"]);
        Assert.True(En.ContainsKey("Movido para a Lixeira"));
    }

    [Fact]
    public void Nenhuma_traducao_vazia()
    {
        var empty = En.Where(kv => string.IsNullOrWhiteSpace(kv.Value) && !string.IsNullOrWhiteSpace(kv.Key)).Select(kv => kv.Key).ToList();
        Assert.Empty(empty);
    }
}

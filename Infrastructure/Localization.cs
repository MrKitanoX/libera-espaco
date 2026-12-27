using System.Globalization;
using System.Reflection;
using System.Text.Json;
using System.Windows.Markup;

namespace LiberaEspaco;

/// <summary>
/// Tradução. O texto em português é a própria chave: L.T("Cancelar") devolve "Cancel" em inglês.
/// As traduções ficam em Resources/en.json (recurso embutido). Frases com valores usam L.F("{0} itens", n).
/// </summary>
public static class L
{
    private static Dictionary<string, string> _en = new(StringComparer.Ordinal);
    private static readonly HashSet<string> Missing = new(StringComparer.Ordinal);

    /// <summary>"pt" ou "en", já resolvido a partir da configuração.</summary>
    public static string Language { get; private set; } = "pt";
    public static bool IsEnglish => Language == "en";

    /// <summary>setting: system, pt ou en. "system" usa português se o Windows estiver em português, senão inglês.</summary>
    public static void Init(string setting)
    {
        Language = setting switch
        {
            "pt" => "pt",
            "en" => "en",
            _ => CultureInfo.CurrentUICulture.TwoLetterISOLanguageName == "pt" ? "pt" : "en"
        };
        if (!IsEnglish) return;
        try
        {
            _en = LoadAll();
        }
        catch { /* sem tradução: fica em português */ }
    }

    public static string T(string pt)
    {
        if (!IsEnglish || string.IsNullOrEmpty(pt)) return pt;
        if (_en.TryGetValue(pt, out var en)) return en;
        lock (Missing) Missing.Add(pt);
        return pt;
    }

    /// <summary>Frase com valores: L.F("{0} itens selecionados", n).</summary>
    public static string F(string ptFormat, params object?[] args) => string.Format(CultureInfo.CurrentCulture, T(ptFormat), args);

    /// <summary>Singular ou plural: L.P(n, "{0} item", "{0} itens").</summary>
    public static string P(long n, string ptOne, string ptMany) => F(n == 1 ? ptOne : ptMany, n);

    public static IReadOnlyCollection<string> MissingKeys { get { lock (Missing) return Missing.ToList(); } }
    public static IReadOnlyDictionary<string, string> English => _en;

    /// <summary>Carrega o dicionário inglês sem trocar o idioma (para testes e diagnóstico).</summary>
    public static IReadOnlyDictionary<string, string> LoadEnglishDictionary() => LoadAll();

    /// <summary>Junta en.json e os en.&lt;módulo&gt;.json. Em chave repetida vale o en.json.</summary>
    private static Dictionary<string, string> LoadAll()
    {
        var asm = Assembly.GetExecutingAssembly();
        var all = new Dictionary<string, string>(StringComparer.Ordinal);
        var names = asm.GetManifestResourceNames().Where(n => n.StartsWith("LiberaEspaco.Resources.en", StringComparison.Ordinal) && n.EndsWith(".json", StringComparison.Ordinal))
            .OrderBy(n => n == "LiberaEspaco.Resources.en.json" ? 0 : 1).ThenBy(n => n, StringComparer.Ordinal);
        foreach (var name in names)
        {
            using var s = asm.GetManifestResourceStream(name);
            if (s is null) continue;
            foreach (var (pt, en) in JsonSerializer.Deserialize<Dictionary<string, string>>(s) ?? [])
                all.TryAdd(pt, en);
        }
        return all;
    }
}

/// <summary>No XAML: Text="{l:T 'Cancelar'}".</summary>
[MarkupExtensionReturnType(typeof(string))]
public sealed class TExtension : MarkupExtension
{
    public TExtension() { }
    public TExtension(string text) => Text = text;
    [ConstructorArgument("text")] public string Text { get; set; } = "";
    public override object ProvideValue(IServiceProvider serviceProvider) => L.T(Text);
}

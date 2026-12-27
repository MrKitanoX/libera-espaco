using System.Globalization;
using System.Text;
using LiberaEspaco.Models;

namespace LiberaEspaco.Services;

/// <summary>Exporta a lista de programas instalados para CSV (abre no Excel) ou texto simples.</summary>
public static class ProgramListExport
{
    public static void Save(string file, IReadOnlyList<InstalledApp> apps)
    {
        var text = Path.GetExtension(file).Equals(".txt", StringComparison.OrdinalIgnoreCase)
            ? ToText(apps)
            : ToCsv(apps, CultureInfo.CurrentCulture.TextInfo.ListSeparator);
        // com BOM: sem ele o Excel lê os acentos errado
        File.WriteAllText(file, text, new UTF8Encoding(encoderShouldEmitUTF8Identifier: true));
    }

    /// <summary>Tamanho e data ficam vazios quando o programa não informa.</summary>
    public static string ToCsv(IEnumerable<InstalledApp> apps, string separator)
    {
        var sb = new StringBuilder();
        void Row(params string[] cells) => sb.AppendJoin(separator, cells.Select(c => Escape(c, separator))).Append("\r\n");
        Row(L.T("Nome"), L.T("Versão"), L.T("Fabricante"), L.T("Tamanho (MB)"), L.T("Instalado em"), L.T("Tipo"), L.T("Pasta"));
        foreach (var a in apps)
            Row(a.Name, a.Version, a.Publisher,
                a.EstimatedSizeBytes > 0 ? (a.EstimatedSizeBytes / 1048576.0).ToString("0.##", CultureInfo.CurrentCulture) : "",
                a.InstallDate?.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture) ?? "",
                a.KindText, a.InstallLocation);
        return sb.ToString();
    }

    public static string ToText(IReadOnlyCollection<InstalledApp> apps)
    {
        var sb = new StringBuilder();
        sb.Append(L.P(apps.Count, "{0} programa em ", "{0} programas em ")).Append(DateTime.Now.ToString("g")).Append("\r\n\r\n");
        foreach (var a in apps)
            sb.AppendJoin("  •  ", new[] { a.Name, a.Version, a.Publisher, a.EstimatedSizeBytes > 0 ? a.SizeText : "" }.Where(p => p.Length > 0)).Append("\r\n");
        return sb.ToString();
    }

    private static string Escape(string value, string separator)
    {
        var v = value.ReplaceLineEndings(" ");
        // nome começando por = + - @ viraria fórmula na planilha
        if (v.Length > 0 && v[0] is '=' or '+' or '-' or '@' or '\t') v = "'" + v;
        return v.Contains('"') || v.Contains(separator, StringComparison.Ordinal) ? "\"" + v.Replace("\"", "\"\"") + "\"" : v;
    }
}

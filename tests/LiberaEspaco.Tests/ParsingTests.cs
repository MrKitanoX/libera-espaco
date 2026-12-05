using System.Globalization;
using System.Text;
using LiberaEspaco.Models;
using LiberaEspaco.Services;
using Xunit;

namespace LiberaEspaco.Tests;

public class ParsingTests
{
    [Theory]
    [InlineData("\"C:\\Program Files\\App\\unins000.exe\" /SILENT", "C:\\Program Files\\App\\unins000.exe", "/SILENT")]
    [InlineData("\"C:\\Program Files\\App\\unins000.exe\"", "C:\\Program Files\\App\\unins000.exe", "")]
    [InlineData("C:\\Program Files\\App\\uninst.exe /S /norestart", "C:\\Program Files\\App\\uninst.exe", "/S /norestart")]
    [InlineData("MsiExec.exe /X{12345678-ABCD-1234-ABCD-1234567890AB}", "MsiExec.exe", "/X{12345678-ABCD-1234-ABCD-1234567890AB}")]
    [InlineData("rundll32 shell32.dll,Control_RunDLL", "rundll32", "shell32.dll,Control_RunDLL")]
    [InlineData("  ", "", "")]
    [InlineData("\"C:\\sem fim.exe", "C:\\sem fim.exe", "")]
    public void CommandLine_Split_separa_exe_e_argumentos(string cmd, string exe, string args)
    {
        var (e, a) = CommandLine.Split(cmd);
        Assert.Equal(exe, e);
        Assert.Equal(args, a);
    }

    [Theory]
    [InlineData(0, "0 B")]
    [InlineData(1023, "1023 B")]
    [InlineData(1024, "1 KB")]
    [InlineData(1536, "1.5 KB")]
    [InlineData(10L * 1024 * 1024 * 1024, "10 GB")]
    [InlineData(3L * 1024 * 1024 * 1024 * 1024, "3 TB")]
    public void Format_Bytes_usa_a_maior_unidade(long bytes, string expected)
    {
        var old = CultureInfo.CurrentCulture;
        CultureInfo.CurrentCulture = CultureInfo.InvariantCulture;
        try { Assert.Equal(expected, Format.Bytes(bytes)); }
        finally { CultureInfo.CurrentCulture = old; }
    }

    private static string Row(params string[] cols)
    {
        int[] widths = [22, 24, 12, 12];
        var sb = new StringBuilder();
        for (var i = 0; i < cols.Length; i++) sb.Append(i < widths.Length ? cols[i].PadRight(widths[i]) : cols[i]);
        return sb.ToString().TrimEnd();
    }

    [Fact]
    public void ParseTables_le_as_duas_tabelas_do_winget_upgrade()
    {
        var dashes = new string('-', 78);
        var output = string.Join("\r\n",
            "\uFEFF" + Row("Name", "Id", "Version", "Available", "Source"),
            dashes,
            Row("Git", "Git.Git", "2.40.0", "2.41.0", "winget"),
            Row("Microsoft Edge", "Microsoft.Edge", "120.0.1", "121.0.2", "winget"),
            "2 upgrades available.",
            "",
            "The following packages have an upgrade available, but require explicit targeting for upgrade:",
            Row("Name", "Id", "Version", "Available", "Source"),
            dashes,
            Row("Discord", "Discord.Discord", "1.0.9", "1.0.10", "winget"));

        var items = UpdatesService.ParseTables(output);

        Assert.Equal(3, items.Count);
        Assert.Equal("Microsoft Edge", items[1].Name);
        Assert.Equal("Microsoft.Edge", items[1].Id);
        Assert.Equal("120.0.1", items[1].Version);
        Assert.Equal("121.0.2", items[1].Available);
        Assert.False(items[0].ExplicitOnly);
        Assert.True(items[0].IsSelected);
        Assert.Equal("Discord.Discord", items[2].Id);
        Assert.True(items[2].ExplicitOnly);
        Assert.False(items[2].IsSelected);
    }

    [Fact]
    public void ParseTables_entende_cabecalho_em_portugues()
    {
        // "Versão disponível" tem espaço simples e continua sendo uma coluna só
        int[] widths = [22, 24, 12, 20];
        string R(params string[] c) => string.Concat(c.Select((s, i) => i < widths.Length ? s.PadRight(widths[i]) : s)).TrimEnd();
        var output = string.Join("\n",
            R("Nome", "ID", "Versão", "Versão disponível", "Origem"),
            new string('-', 86),
            R("7-Zip", "7zip.7zip", "23.01", "24.08", "winget"));

        var item = Assert.Single(UpdatesService.ParseTables(output));
        Assert.Equal("7zip.7zip", item.Id);
        Assert.Equal("24.08", item.Available);
    }

    [Fact]
    public void ParseTables_sem_tabela_nao_devolve_nada()
    {
        Assert.Empty(UpdatesService.ParseTables("Nenhuma atualização disponível."));
        Assert.Empty(UpdatesService.ParseTables(""));
    }

    [Fact]
    public void FilterRegToValue_mantem_so_a_chave_principal_e_o_valor()
    {
        using var tmp = new TestSetup.TempFolder();
        var file = Path.Combine(tmp.Path, "backup.reg");
        var reg = string.Join("\r\n",
            "Windows Registry Editor Version 5.00",
            "",
            "[HKEY_CURRENT_USER\\Software\\Teste]",
            "\"Outro\"=\"x\"",
            "\"Alvo\"=hex:01,02,03,\\",
            "  04,05",
            "\"Alvo2\"=\"nao confundir com o prefixo\"",
            "@=\"padrao\"",
            "",
            "[HKEY_CURRENT_USER\\Software\\Teste\\Sub]",
            "\"Alvo\"=\"da subchave\"",
            "");
        File.WriteAllText(file, reg, Encoding.Unicode);

        RemovalService.FilterRegToValue(file, "Alvo");

        var result = BackupService.ReadRegText(file);
        Assert.Contains("Windows Registry Editor Version 5.00", result);
        Assert.Contains("[HKEY_CURRENT_USER\\Software\\Teste]", result);
        Assert.Contains("\"Alvo\"=hex:01,02,03,\\\r\n  04,05", result);
        Assert.DoesNotContain("Outro", result);
        Assert.DoesNotContain("Alvo2", result);
        Assert.DoesNotContain("@=", result);
        Assert.DoesNotContain("\\Sub]", result);
        Assert.DoesNotContain("da subchave", result);
    }

    [Fact]
    public void FilterRegToValue_valor_padrao()
    {
        using var tmp = new TestSetup.TempFolder();
        var file = Path.Combine(tmp.Path, "padrao.reg");
        File.WriteAllText(file, "Windows Registry Editor Version 5.00\r\n\r\n[HKEY_CURRENT_USER\\Software\\T]\r\n@=\"padrao\"\r\n\"A\"=\"b\"\r\n", Encoding.Unicode);

        RemovalService.FilterRegToValue(file, "");

        var result = BackupService.ReadRegText(file);
        Assert.Contains("@=\"padrao\"", result);
        Assert.DoesNotContain("\"A\"", result);
    }
}

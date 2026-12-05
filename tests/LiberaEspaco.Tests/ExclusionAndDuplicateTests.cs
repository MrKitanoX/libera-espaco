using LiberaEspaco.Services;
using Xunit;

namespace LiberaEspaco.Tests;

public class ExclusionTests
{
    private static readonly string[] Rules =
    [
        ExclusionService.Norm(@"C:\Jogos\Salvos\"),
        ExclusionService.Norm(@"D:/Fotos"),
        ExclusionService.Norm(@"HKEY_CURRENT_USER\Software\MeuApp"),
        ExclusionService.Norm(@"E:\"),
    ];

    [Theory]
    [InlineData(@"C:\Jogos\Salvos", true)]
    [InlineData(@"c:\jogos\salvos\slot1.sav", true)]
    [InlineData(@"C:\Jogos\Salvos\Antigos\x", true)]
    [InlineData(@"C:\Jogos\SalvosExtras", false)]
    [InlineData(@"C:\Jogos", false)]
    [InlineData(@"D:\Fotos\2026\a.jpg", true)]
    [InlineData(@"D:/Fotos/b.jpg", true)]
    [InlineData(@"D:\Fotografia", false)]
    [InlineData(@"HKEY_CURRENT_USER\Software\MeuApp\Config", true)]
    [InlineData(@"HKEY_CURRENT_USER\Software\MeuApp2", false)]
    [InlineData(@"E:\qualquer\coisa.txt", true)]
    [InlineData(@"F:\coisa.txt", false)]
    [InlineData("", false)]
    [InlineData(null, false)]
    public void Matches_cobre_o_item_e_o_que_esta_dentro(string? path, bool expected) =>
        Assert.Equal(expected, ExclusionService.Matches(path, Rules));

    [Fact]
    public void Norm_tira_barra_final_mas_mantem_raiz()
    {
        Assert.Equal(@"C:\A\B", ExclusionService.Norm(@" C:/A/B// "));
        Assert.Equal(@"C:\", ExclusionService.Norm(@"C:\"));
    }
}

public class DuplicateTests
{
    [Fact]
    public async Task ScanAsync_encontra_copias_identicas_e_ignora_excecoes()
    {
        using var tmp = new TestSetup.TempFolder();
        var same = new string('x', 5000);
        var a = tmp.Write(@"a\foto.jpg", same);
        var b = tmp.Write(@"b\copia.jpg", same);
        tmp.Write(@"c\diferente.jpg", new string('y', 5000)); // mesmo tamanho, conteúdo diferente
        tmp.Write(@"d\pequeno.txt", "x");                       // abaixo do tamanho mínimo
        tmp.Write(@"node_modules\foto.jpg", same);              // pasta de desenvolvimento

        var groups = await DuplicateService.ScanAsync([tmp.Path], 100, false, null, CancellationToken.None);

        var g = Assert.Single(groups);
        Assert.Equal(5000, g.Size);
        Assert.Equal(new[] { a, b }.Order(StringComparer.OrdinalIgnoreCase), g.Files.Select(f => f.Path).Order(StringComparer.OrdinalIgnoreCase));
        Assert.Equal(5000, g.Recoverable);

        DuplicateService.AutoSelect(groups, "shortest");
        Assert.Single(g.Files, f => !f.IsSelected);

        // "Nunca sugerir" a pasta b: a cópia some e não sobra grupo
        // (as configurações ficam na pasta temporária dos testes, nunca nas do usuário)
        Assert.StartsWith(TestSetup.DataDir, SettingsService.FilePath);
        try
        {
            Assert.True(ExclusionService.Add(Path.GetDirectoryName(b)!, "duplicates"));
            Assert.True(ExclusionService.IsExcluded(b));
            Assert.Empty(await DuplicateService.ScanAsync([tmp.Path], 100, false, null, CancellationToken.None));
        }
        finally { ExclusionService.Clear(); }
    }

    [Fact]
    public async Task ScanAsync_hard_link_nao_conta_como_copia()
    {
        using var tmp = new TestSetup.TempFolder();
        var a = tmp.Write("original.bin", new string('z', 4096));
        var link = Path.Combine(tmp.Path, "link.bin");
        if (!CreateHardLink(link, a, IntPtr.Zero)) return; // sistema de arquivos sem hard links (ex.: FAT)

        Assert.Empty(await DuplicateService.ScanAsync([tmp.Path], 100, false, null, CancellationToken.None));
    }

    [System.Runtime.InteropServices.DllImport("kernel32.dll", CharSet = System.Runtime.InteropServices.CharSet.Unicode, SetLastError = true)]
    private static extern bool CreateHardLink(string newFile, string existingFile, IntPtr security);
}

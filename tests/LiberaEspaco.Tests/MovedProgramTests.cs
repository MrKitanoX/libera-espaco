using LiberaEspaco.Models;
using LiberaEspaco.Native;
using LiberaEspaco.Services;
using LiberaEspaco.ViewModels;
using Xunit;

namespace LiberaEspaco.Tests;

/// <summary>O que as outras páginas fazem com um programa que foi movido de disco. Só pastas próprias, dentro do %TEMP%.</summary>
public class MovedProgramTests : IDisposable
{
    private readonly TestSetup.TempFolder _tmp = new();
    private readonly string _name = "Zqxjogo" + Guid.NewGuid().ToString("N")[..8];
    private string Source => Path.Combine(_tmp.Path, "instalados", _name);
    private string Target => Path.Combine(_tmp.Path, "outro", _name);

    public MovedProgramTests()
    {
        MoveFolderService.JournalOverride = Path.Combine(_tmp.Path, "moved.json");
        _tmp.Write(@"instalados\" + _name + @"\jogo.bin", new string('x', 5000));
        MoveFolderService.Move(Source, Target, null, CancellationToken.None, MoveFolderService.JournalOverride);
    }

    public void Dispose()
    {
        MoveFolderService.JournalOverride = null;
        MoveFolderService.Reload();
        if (Junction.IsLink(Source)) Directory.Delete(Source, false);
        _tmp.Dispose();
    }

    private Task<List<LeftoverItem>> Scan(string? install = null)
        => LeftoverScanner.ScanAsync(new InstalledApp { Name = _name, InstallLocation = install ?? Source }, null, CancellationToken.None);

    [Fact]
    public void Destino_tem_nome_neutro_e_protegido()
    {
        var target = MoveFolderService.TargetFor(@"C:\Jogos\Um", @"Q:\");
        Assert.Equal(@"Q:\Programas movidos\Um", target);
        Assert.True(DiskService.IsProtectedForDelete(@"Q:\Programas movidos"));
        Assert.True(MoveFolderService.IsInsideMoved(@"Q:\Programas movidos\Um\dados"));
        Assert.False(MoveFolderService.IsInsideMoved(@"Q:\Outra\Um"));
        Assert.False(DiskService.IsProtectedForDelete(@"Q:\Outra\Um"));
    }

    [Fact]
    public void Pasta_em_uso_nao_pode_ser_apagada_mas_o_que_ha_dentro_pode()
    {
        Assert.True(DiskService.IsProtectedForDelete(Target));
        Assert.True(DiskService.IsProtectedForDelete(Path.GetDirectoryName(Target)!));
        Assert.False(DiskService.IsProtectedForDelete(Path.Combine(Target, "jogo.bin")));
        Directory.Delete(Source, false);
        Assert.False(DiskService.IsProtectedForDelete(Target)); // abandonada: a página oferece apagar
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)] // o desinstalador tirou o atalho e deixou os arquivos
    public async Task Varredura_acha_os_arquivos_no_outro_disco_e_a_remocao_leva_o_atalho(bool linkGone)
    {
        if (linkGone) Directory.Delete(Source, false);
        var items = await Scan();
        var item = Assert.Single(items, i => i.Kind == LeftoverKind.Folder && i.Path.StartsWith(_tmp.Path, StringComparison.OrdinalIgnoreCase));
        Assert.Equal(Target, item.Path, ignoreCase: true);
        Assert.Equal(5000, item.SizeBytes);

        Directory.Delete(Target, true); // no lugar da Lixeira
        MoveFolderService.Forget(Target);
        Assert.False(Directory.Exists(Source) || Junction.IsLink(Source));
        Assert.Empty(MoveFolderService.Load(MoveFolderService.JournalOverride));
    }

    [Fact]
    public async Task Outro_programa_nao_recebe_os_arquivos_movidos()
    {
        var other = Path.Combine(_tmp.Path, "instalados", "Outro");
        Directory.CreateDirectory(other);
        var items = await LeftoverScanner.ScanAsync(new InstalledApp { Name = "Zqyoutro", InstallLocation = other }, null, CancellationToken.None);
        Assert.DoesNotContain(items, i => i.Path.Contains(_name, StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public void Programa_dentro_de_uma_pasta_movida_so_leva_a_parte_dele()
    {
        Directory.CreateDirectory(Path.Combine(Target, "A"));
        Directory.CreateDirectory(Path.Combine(Target, "B"));
        Assert.Empty(MoveFolderService.FilesOf(Path.Combine(Source, "A"))); // pelo atalho já se chega lá
        Directory.Delete(Source, false);
        Assert.Equal(Path.Combine(Target, "A"), Assert.Single(MoveFolderService.FilesOf(Path.Combine(Source, "A"))).Path, ignoreCase: true);
    }

    [Fact]
    public void Sem_o_atalho_a_lista_avisa_e_da_para_trazer_de_volta()
    {
        MovedFolder Entry() => Assert.Single(MoveFolderService.Load(MoveFolderService.JournalOverride));
        Assert.True(new MovedRow(Entry()) is { IsFine: true, CanGoBack: true, CanDiscard: false, Problem: "" });
        Directory.Delete(Source, false);
        Assert.True(new MovedRow(Entry()) is { IsFine: false, CanGoBack: true, CanDiscard: true, Problem.Length: > 0 });

        MoveFolderService.MoveBack(Entry(), null, CancellationToken.None, MoveFolderService.JournalOverride);
        Assert.False(Junction.IsLink(Source));
        Assert.True(File.Exists(Path.Combine(Source, "jogo.bin")));
        Assert.False(Directory.Exists(Target));
    }

    [Fact]
    public void Reinstalado_no_endereco_antigo_nao_e_tocado()
    {
        Directory.Delete(Source, false);
        _tmp.Write(@"instalados\" + _name + @"\novo.bin", "novo");
        var m = Assert.Single(MoveFolderService.Load(MoveFolderService.JournalOverride));
        Assert.True(new MovedRow(m) is { CanGoBack: false, CanDiscard: true });
        Assert.Throws<MoveException>(() => MoveFolderService.MoveBack(m, null, CancellationToken.None, MoveFolderService.JournalOverride));
        MoveFolderService.Forget(Target);
        Assert.True(File.Exists(Path.Combine(Source, "novo.bin")));
    }

    [Fact]
    public void Disco_desligado_nao_oferece_nada()
    {
        var letter = Enumerable.Range('E', 22).Select(c => (char)c + @":\").First(d => !Directory.Exists(d));
        Assert.True(new MovedRow(new MovedFolder { Source = Source, Target = letter + @"Programas movidos\X", Stage = MoveStage.Done }) is { CanGoBack: false, CanDiscard: false, HasFiles: false });
    }
}

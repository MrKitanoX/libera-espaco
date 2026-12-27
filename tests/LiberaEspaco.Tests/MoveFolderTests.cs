using System.Text.Json;
using LiberaEspaco.Native;
using LiberaEspaco.Services;
using Xunit;

namespace LiberaEspaco.Tests;

/// <summary>Usa só pastas próprias dentro do %TEMP%; a regra de ser outro disco fica na página.</summary>
public class MoveFolderTests : IDisposable
{
    private readonly TestSetup.TempFolder _tmp = new();
    private string Source => Path.Combine(_tmp.Path, "jogos", "Jogo");
    private string Target => Path.Combine(_tmp.Path, "outro", "Jogo");
    private string Journal => Path.Combine(_tmp.Path, "moved.json");
    private string Temp => Source + MoveFolderService.TempSuffix;
    public void Dispose() => _tmp.Dispose();

    private Dictionary<string, string> Fill()
    {
        _tmp.Write(@"jogos\Jogo\jogo.exe", "programa");
        _tmp.Write(@"jogos\Jogo\dados\nível 1\mapa.pak", new string('x', 3_000_000));
        var locked = _tmp.Write(@"jogos\Jogo\leia-me.txt", "só leitura");
        File.SetLastWriteTimeUtc(locked, new DateTime(2020, 1, 2, 3, 4, 5, DateTimeKind.Utc));
        File.SetAttributes(locked, FileAttributes.ReadOnly);
        Directory.CreateDirectory(Path.Combine(Source, "vazia"));
        return Snapshot(Source);
    }

    private static Dictionary<string, string> Snapshot(string root)
        => Directory.GetFileSystemEntries(root, "*", SearchOption.AllDirectories).ToDictionary(p => Path.GetRelativePath(root, p),
            p => Directory.Exists(p) ? "pasta" : File.ReadAllText(p) + File.GetLastWriteTimeUtc(p) + (File.GetAttributes(p) & FileAttributes.ReadOnly));

    private void SaveJournal(MoveStage stage)
        => File.WriteAllText(Journal, JsonSerializer.Serialize(new[] { new { source = Source, target = Target, bytes = 1, when = DateTime.Now, stage = (int)stage } }));

    private void AssertUntouched(Dictionary<string, string> before)
    {
        Assert.False(Junction.IsLink(Source));
        Assert.Equal(before, Snapshot(Source));
        Assert.False(Directory.Exists(Target) || Directory.Exists(Temp));
        Assert.Empty(MoveFolderService.Load(Journal));
    }

    [Fact]
    public void Vai_e_volta_sem_mudar_nada()
    {
        var before = Fill();
        var m = MoveFolderService.Move(Source, Target, null, CancellationToken.None, Journal);

        Assert.True(Junction.PointsTo(Source, Target));
        Assert.Equal(before, Snapshot(Source)); // pelo endereço antigo tudo continua igual
        Assert.False(Directory.Exists(Temp));
        Assert.Equal(MoveStage.Done, Assert.Single(MoveFolderService.Load(Journal)).Stage);
        File.WriteAllText(Path.Combine(Source, "save.dat"), "novo"); // o jogo segue gravando

        MoveFolderService.MoveBack(m, null, CancellationToken.None, Journal);
        Assert.False(Junction.IsLink(Source));
        Assert.Equal(before.Append(new("save.dat", "")).Select(x => x.Key).Order(), Snapshot(Source).Keys.Order());
        Assert.False(Directory.Exists(Target));
        Assert.Empty(MoveFolderService.Load(Journal));
    }

    [Fact]
    public void Arquivo_aberto_impede_e_nada_muda()
    {
        var before = Fill();
        using (new FileStream(Path.Combine(Source, "jogo.exe"), FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
            Assert.Contains("usando a pasta", Assert.Throws<MoveException>(() => MoveFolderService.Move(Source, Target, null, CancellationToken.None, Journal)).Message);
        AssertUntouched(before);
    }

    [Fact]
    public void Volta_com_arquivo_aberto_continua_no_outro_disco()
    {
        var before = Fill();
        var m = MoveFolderService.Move(Source, Target, null, CancellationToken.None, Journal);
        using (new FileStream(Path.Combine(Target, "jogo.exe"), FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
            Assert.Throws<MoveException>(() => MoveFolderService.MoveBack(m, null, CancellationToken.None, Journal));
        Assert.True(Junction.PointsTo(Source, Target));
        Assert.Equal(before, Snapshot(Source));
        Assert.False(Directory.Exists(Temp));
        Assert.Equal(MoveStage.Done, Assert.Single(MoveFolderService.Load(Journal)).Stage);
    }

    [Fact]
    public void Cancelar_no_meio_nao_deixa_rastro()
    {
        var before = Fill();
        using var cts = new CancellationTokenSource();
        var progress = new Direct(p => { if (p.Percent > 1) cts.Cancel(); });
        for (var i = 0; i < 40; i++) _tmp.Write(@"jogos\Jogo\muitos\" + i + ".bin", new string((char)('a' + i % 20), 2_000_000));
        before = Snapshot(Source);
        cts.CancelAfter(30);
        try { MoveFolderService.Move(Source, Target, progress, cts.Token, Journal); Assert.Fail("deveria ter cancelado"); }
        catch (OperationCanceledException) { }
        AssertUntouched(before);
    }

    private sealed class Direct(Action<MoveProgress> act) : IProgress<MoveProgress> { public void Report(MoveProgress value) => act(value); }

    [Fact]
    public void Atalho_dentro_da_pasta_e_recusado()
    {
        Fill();
        var outside = Path.Combine(_tmp.Path, "fora");
        Directory.CreateDirectory(outside);
        Junction.Create(Path.Combine(Source, "atalho"), outside);
        Assert.Throws<MoveException>(() => MoveFolderService.Move(Source, Target, null, CancellationToken.None, Journal));
        Assert.True(Directory.Exists(outside));
        Assert.False(Directory.Exists(Target));
    }

    [Theory]
    [InlineData(MoveStage.Copying, false)] // desligou copiando
    [InlineData(MoveStage.Switching, false)] // desligou depois de conferir
    [InlineData(MoveStage.Switching, true)] // desligou entre renomear e criar a junção
    public void Queda_de_energia_na_ida_volta_ao_original(MoveStage stage, bool renamed)
    {
        var before = Fill();
        Directory.CreateDirectory(Target);
        File.WriteAllText(Path.Combine(Target, "parcial.bin"), "metade");
        if (renamed) Directory.Move(Source, Temp);
        SaveJournal(stage);
        Assert.Equal(1, MoveFolderService.Recover(Journal));
        AssertUntouched(before);
    }

    [Fact]
    public void Queda_de_energia_apagando_o_original_termina_a_ida()
    {
        var before = Fill();
        MoveFolderService.Move(Source, Target, null, CancellationToken.None, Journal);
        Directory.CreateDirectory(Temp);
        File.WriteAllText(Path.Combine(Temp, "resto.bin"), "x");
        SaveJournal(MoveStage.Switching);
        Assert.Equal(1, MoveFolderService.Recover(Journal));
        Assert.False(Directory.Exists(Temp));
        Assert.Equal(before, Snapshot(Source));
        Assert.Equal(MoveStage.Done, Assert.Single(MoveFolderService.Load(Journal)).Stage);
    }

    [Theory]
    [InlineData("copiando")]
    [InlineData("renomeado")]
    [InlineData("sem junção")]
    [InlineData("apagando")]
    public void Queda_de_energia_na_volta_nunca_perde_a_pasta(string point)
    {
        var before = Fill();
        MoveFolderService.Move(Source, Target, null, CancellationToken.None, Journal);
        var leaving = Target + MoveFolderService.TempSuffix;
        void CopyBack() { foreach (var f in before.Keys.Where(k => before[k] != "pasta")) { Directory.CreateDirectory(Path.GetDirectoryName(Path.Combine(Temp, f))!); File.Copy(Path.Combine(Source, f), Path.Combine(Temp, f)); } Directory.CreateDirectory(Path.Combine(Temp, "vazia")); }
        if (point == "copiando") { Directory.CreateDirectory(Temp); File.WriteAllText(Path.Combine(Temp, "parcial"), "x"); SaveJournal(MoveStage.CopyingBack); }
        else
        {
            CopyBack();
            SaveJournal(MoveStage.SwitchingBack);
            Directory.Move(Target, leaving);
            if (point != "renomeado") Directory.Delete(Source, false);
            if (point == "apagando") { Directory.Move(Temp, Source); File.Delete(Path.Combine(leaving, "jogo.exe")); }
        }
        Assert.Equal(1, MoveFolderService.Recover(Journal));
        Assert.Equal(before, Snapshot(Source));
        Assert.False(Directory.Exists(Temp) || Directory.Exists(leaving));
        Assert.Equal(point is "copiando" or "renomeado", Junction.IsLink(Source));
    }

    [Fact]
    public void Pastas_do_sistema_sao_recusadas()
    {
        Assert.NotNull(MoveFolderService.WhyNot(Environment.GetFolderPath(Environment.SpecialFolder.Windows)));
        Assert.NotNull(MoveFolderService.WhyNot(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles)));
        Assert.NotNull(MoveFolderService.WhyNot(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile)));
        Assert.NotNull(MoveFolderService.WhyNot(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "Common Files")));
        Assert.NotNull(MoveFolderService.WhyNot(@"C:\"));
        Assert.NotNull(MoveFolderService.WhyNot(@"C:\nao-existe-" + Guid.NewGuid()));
        Assert.NotNull(MoveFolderService.WhyNot(AppContext.BaseDirectory));
        Fill();
        Assert.Null(MoveFolderService.WhyNot(Source));
        MoveFolderService.Move(Source, Target, null, CancellationToken.None, Journal);
        Assert.NotNull(MoveFolderService.WhyNot(Path.Combine(Source, "dados"))); // já é atalho
    }
}

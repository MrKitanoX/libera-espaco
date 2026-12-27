using System.Diagnostics;
using LiberaEspaco.Services;
using Xunit;

namespace LiberaEspaco.Tests;

public class CleanupSafetyTests
{
    private static CleanupCategory Category(params CleanTarget[] targets) => new() { Id = "t", Name = "Teste", Targets = [.. targets] };

    private static void Age(string path, int days)
    {
        var when = DateTime.UtcNow.AddDays(-days);
        if (Directory.Exists(path)) { Directory.SetCreationTimeUtc(path, when); Directory.SetLastWriteTimeUtc(path, when); }
        else { File.SetCreationTimeUtc(path, when); File.SetLastWriteTimeUtc(path, when); }
    }

    /// <summary>Junção de pasta: não exige administrador.</summary>
    internal static bool Junction(string link, string target)
    {
        using var p = Process.Start(new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, "cmd.exe"), "/c mklink /J \"" + link + "\" \"" + target + "\"") { CreateNoWindow = true, UseShellExecute = false, RedirectStandardOutput = true })!;
        p.WaitForExit();
        return p.ExitCode == 0;
    }

    [Fact]
    public async Task Arquivo_recem_extraido_com_data_antiga_e_preservado()
    {
        using var tmp = new TestSetup.TempFolder();
        var fresh = tmp.Write("extraido.dll", "novo");
        File.SetLastWriteTimeUtc(fresh, DateTime.UtcNow.AddYears(-3)); // como faz um descompactador
        var old = tmp.Write("velho.tmp", "velho");
        Age(old, 3);
        Directory.CreateDirectory(Path.Combine(tmp.Path, "recem-criada"));

        var r = await CleanupService.CleanAsync([Category(new CleanTarget(tmp.Path, MinAgeHours: 1))], null, CancellationToken.None);

        Assert.True(File.Exists(fresh));
        Assert.False(File.Exists(old));
        Assert.True(Directory.Exists(Path.Combine(tmp.Path, "recem-criada")));
        Assert.Equal(1, r.FilesDeleted);
        Assert.Equal(5, r.BytesFreed);
    }

    [Fact]
    public async Task Pasta_temporaria_em_uso_fica_inteira()
    {
        using var tmp = new TestSetup.TempFolder();
        var tool = tmp.Write(@"emuso\sdk\ferramenta.dll", "x");
        var recent = tmp.Write(@"emuso\saida\hoje.txt", "x");
        var abandoned = tmp.Write(@"velha\sub\resto.dll", "x");
        var loose = tmp.Write("solto.tmp", "x");
        foreach (var f in new[] { tool, abandoned, loose }) Age(f, 30);
        File.SetCreationTimeUtc(recent, DateTime.UtcNow.AddHours(-3));
        File.SetLastWriteTimeUtc(recent, DateTime.UtcNow.AddHours(-3));
        foreach (var d in Directory.GetDirectories(tmp.Path, "*", SearchOption.AllDirectories)) Directory.SetCreationTimeUtc(d, DateTime.UtcNow.AddDays(-2));

        var r = await CleanupService.CleanAsync([Category(new CleanTarget(tmp.Path, MinAgeHours: 1, KeepActiveHours: 24))], null, CancellationToken.None);

        Assert.True(File.Exists(tool) && File.Exists(recent));
        Assert.False(File.Exists(abandoned) || File.Exists(loose));
        Assert.False(Directory.Exists(Path.Combine(tmp.Path, "velha")));
        var item = Assert.Single(r.Items);
        Assert.Equal(r.BytesFreed, item.Bytes);
        var s = ViewModels.CleanupSummary.Build(r, TimeSpan.FromSeconds(2), (10, 100), (20, 100));
        Assert.Equal(80, s.DrivePercent);
        Assert.Equal(100, Assert.Single(s.Rows).Part);
    }

    [Fact]
    public void Arquivo_de_outra_categoria_nao_conta_duas_vezes()
    {
        using var tmp = new TestSetup.TempFolder();
        var oldLog = tmp.Write("MSI1.LOG", "x");
        var newLog = tmp.Write("hoje.log", "x");
        var inner = tmp.Write(@"sub\antigo.log", "x");
        foreach (var f in new[] { oldLog, inner }) Age(f, 30);
        Age(newLog, 2);
        var logs = new CleanTarget(tmp.Path, "*.log", Recursive: false, MinAgeHours: 24 * 7);

        Assert.Equal([oldLog], CleanupService.EnumerateTargetFiles(logs).Select(f => f.FullName));
        Assert.Equal(new[] { inner, newLog }.Order(), CleanupService.EnumerateTargetFiles(new CleanTarget(tmp.Path, MinAgeHours: 1, Except: logs)).Select(f => f.FullName).Order());
    }

    [Fact]
    public async Task Limpeza_nao_entra_em_juncao()
    {
        using var tmp = new TestSetup.TempFolder();
        using var outside = new TestSetup.TempFolder();
        var precious = outside.Write("foto.jpg", "importante");
        tmp.Write(@"cache\a.bin", "a");
        if (!Junction(Path.Combine(tmp.Path, "cache", "link"), outside.Path)) return;

        await CleanupService.CleanAsync([Category(new CleanTarget(Path.Combine(tmp.Path, "cache")))], null, CancellationToken.None);
        Assert.True(File.Exists(precious));
        Assert.True(Directory.Exists(Path.Combine(tmp.Path, "cache", "link"))); // o link também fica

        // pasta apagada por inteiro (Windows.old tem várias junções): o link sai, o destino não
        await CleanupService.CleanAsync([Category(new CleanTarget(Path.Combine(tmp.Path, "cache"), DeleteRoot: true))], null, CancellationToken.None);
        Assert.False(Directory.Exists(Path.Combine(tmp.Path, "cache")));
        Assert.True(File.Exists(precious));
    }

    [Fact]
    public async Task Cancelar_conta_o_que_ja_foi_apagado()
    {
        using var tmp = new TestSetup.TempFolder();
        tmp.Write(@"a\1.bin", "12345");
        tmp.Write(@"b\2.bin", "12345");
        using var cts = new CancellationTokenSource();
        var first = Category(new CleanTarget(Path.Combine(tmp.Path, "a")));
        first.PropertyChanged += (_, e) => { if (e.PropertyName == nameof(CleanupCategory.Status)) cts.Cancel(); };

        var r = await CleanupService.CleanAsync([first, Category(new CleanTarget(Path.Combine(tmp.Path, "b")))], null, cts.Token);

        Assert.True(r.Canceled);
        Assert.Equal(5, r.BytesFreed);
        Assert.True(File.Exists(Path.Combine(tmp.Path, "b", "2.bin")));
    }

    [Fact]
    public void Categorias_nao_tem_alvos_repetidos_nem_caminhos_soltos()
    {
        var all = CleanupService.BuildCategories();
        Assert.Equal(all.Count, all.Select(c => c.Id).Distinct().Count());
        foreach (var c in all)
        {
            Assert.Equal(c.Targets.Count, c.Targets.Distinct().Count());
            foreach (var t in c.Targets)
            {
                Assert.True(Path.IsPathFullyQualified(t.Path), c.Id + ": " + t.Path);
                // uma variável vazia não pode virar a raiz da unidade nem o perfil inteiro
                Assert.True(t.Path.TrimEnd('\\').Count(ch => ch == '\\') >= 2 || !t.Recursive || t.DeleteRoot, c.Id + ": " + t.Path);
            }
            for (var i = 0; i < c.Targets.Count; i++)
                for (var j = 0; j < c.Targets.Count; j++)
                    if (i != j && c.Targets[i].Recursive)
                        Assert.False(DiskService.IsUnder(c.Targets[j].Path, c.Targets[i].Path), c.Id + ": " + c.Targets[j].Path + " já está em " + c.Targets[i].Path);
        }
    }

    [Fact]
    public void Limpeza_recomendada_nao_toca_em_logins_nem_arquivos_nao_enviados()
    {
        var paths = CleanupService.BuildCategories().Where(c => c.DefaultSelected).SelectMany(c => c.Targets).Select(t => t.Path).ToList();
        foreach (var bad in new[] { "OfficeFileCache", "INetCookies", @"Steam\htmlcache\Network", @"Spotify\Storage", "Installer2" })
            Assert.DoesNotContain(paths, p => p.Contains(bad, StringComparison.OrdinalIgnoreCase));
        Assert.DoesNotContain(paths, p => p.EndsWith("htmlcache", StringComparison.OrdinalIgnoreCase));
    }

    [Theory]
    [InlineData("5;3\r\n", 5, 3)]
    [InlineData("aviso qualquer\r\n0;0", 0, 0)]
    public void Pontos_de_restauracao_le_a_saida(string output, int total, int old) => Assert.Equal((total, old), CleanupService.ParseRestorePoints(output));

    [Theory]
    [InlineData("")]
    [InlineData("Acesso negado")]
    [InlineData("a;b")]
    public void Pontos_de_restauracao_sem_resposta_nao_vira_zero(string output)
    {
        Assert.Null(CleanupService.ParseRestorePoints(output));
        Assert.Equal(L.T("não informado"), CleanupService.RestorePointLabel(null));
    }

    [Fact]
    public void Categoria_ainda_nao_medida_nao_aparece_como_vazia()
    {
        var c = Category();
        Assert.Equal(L.T("não informado"), c.SizeText);
        c.Analyzed = true;
        Assert.Equal(L.T("vazio"), c.SizeText);
    }
}

public class DeleteGuardTests
{
    private static string Special(Environment.SpecialFolder f) => Environment.GetFolderPath(f);

    [Fact]
    public void Pastas_que_contem_pastas_protegidas_tambem_sao_protegidas()
    {
        var profile = Special(Environment.SpecialFolder.UserProfile);
        foreach (var p in new[]
                 {
                     @"C:\", @"C:", Special(Environment.SpecialFolder.Windows), Path.Combine(Special(Environment.SpecialFolder.Windows), "System32", "a.dll"),
                     Path.GetDirectoryName(profile)!, Path.Combine(Path.GetDirectoryName(profile)!, "OutraPessoa"), profile, Path.Combine(profile, "AppData"),
                     Path.Combine(profile, "Downloads"), Special(Environment.SpecialFolder.MyDocuments), @"D:\$Recycle.Bin\S-1-5\$R1.bin", @"D:\System Volume Information",
                     @"C:\Program Files\WindowsApps\App\x.exe", @"C:\pagefile.sys",
                 })
            Assert.True(DiskService.IsProtectedForDelete(p), p);
    }

    [Fact]
    public void Itens_comuns_continuam_liberados()
    {
        foreach (var p in new[]
                 {
                     Path.Combine(Special(Environment.SpecialFolder.UserProfile), "Downloads", "filme.mkv"), @"C:\Windows 11 ISOs\win.iso", @"D:\Jogos\Recovery\a.bin",
                     Path.Combine(Special(Environment.SpecialFolder.LocalApplicationData), "ProgramaAntigo"), @"D:\bootmgr antigo.zip",
                 })
            Assert.False(DiskService.IsProtectedForDelete(p), p);
    }

    [Theory]
    [InlineData(@"C:\Windows", true)]
    [InlineData(@"c:\windows\Temp", true)]
    [InlineData(@"C:\Windows.old", false)]
    [InlineData(@"C:\WindowsBackup\a", false)]
    public void IsUnder_compara_a_pasta_inteira(string path, bool expected) => Assert.Equal(expected, DiskService.IsUnder(path, @"C:\Windows"));

    [Fact]
    public void Tail_mantem_o_fim_do_caminho()
    {
        Assert.Equal(@"C:\a\b", PathText.Tail(@"C:\a\b"));
        var t = PathText.Tail(@"C:\Users\Alguem\Documents\Projetos\2024\Relatorios", 25);
        Assert.Equal(@"…\Projetos\2024\Relatorios", t);
        Assert.Equal(11, PathText.Tail(new string('x', 40), 10).Length);
    }
}

public class DuplicateSafetyTests
{
    private static Task<List<DuplicateGroup>> Scan(string dir) => DuplicateService.ScanAsync([dir], 1, false, null, CancellationToken.None);

    [Fact]
    public async Task Diferenca_depois_dos_primeiros_64_KB_nao_e_duplicado()
    {
        // entre 64 KB e 128 KB só o começo era lido, e arquivos diferentes apareciam como iguais
        using var tmp = new TestSetup.TempFolder();
        var body = new string('a', 100_000);
        tmp.Write("1.bin", body);
        tmp.Write("2.bin", body[..^1] + "b");
        Assert.Empty(await Scan(tmp.Path));

        // e nos maiores, uma diferença no meio
        using var big = new TestSetup.TempFolder();
        var large = new string('a', 400_000).ToCharArray();
        big.Write("1.bin", new string(large));
        large[200_000] = 'b';
        big.Write("2.bin", new string(large));
        Assert.Empty(await Scan(big.Path));
    }

    [Fact]
    public async Task Ultima_copia_nunca_e_liberada_para_apagar()
    {
        using var tmp = new TestSetup.TempFolder();
        foreach (var n in new[] { "a", "b", "c" }) tmp.Write(n + ".bin", "mesmo conteúdo");
        var groups = await Scan(tmp.Path);
        var g = Assert.Single(groups);
        DuplicateService.AutoSelect(groups, "oldest");
        Assert.Equal(2, DuplicateService.SafeToDelete(groups).Count);

        // duas já foram para a Lixeira: marcar a que sobrou é marcar todas
        foreach (var f in g.Files.Where(f => f.IsSelected)) { File.Delete(f.Path); f.Removed = true; f.IsSelected = false; }
        var last = Assert.Single(g.Live);
        last.IsSelected = true;
        Assert.True(g.AllSelected);
        Assert.Empty(DuplicateService.SafeToDelete(groups));
        Assert.Equal(0, g.Recoverable);

        DuplicateService.AutoSelect(groups, "newest");
        Assert.False(last.IsSelected);
    }

    [Fact]
    public async Task Copia_que_ficaria_mudou_ou_sumiu_bloqueia_o_grupo()
    {
        using var tmp = new TestSetup.TempFolder();
        tmp.Write("a.bin", "mesmo conteúdo");
        tmp.Write("b.bin", "mesmo conteúdo");
        var groups = await Scan(tmp.Path);
        DuplicateService.AutoSelect(groups, "oldest");
        var kept = groups[0].Files.Single(f => !f.IsSelected);
        File.WriteAllText(kept.Path, "outra coisa");
        Assert.Empty(DuplicateService.SafeToDelete(groups));
        File.Delete(kept.Path);
        Assert.Empty(DuplicateService.SafeToDelete(groups));
    }
}

public class DiskScanTests
{
    [Fact]
    public async Task Varredura_soma_e_nao_segue_juncao()
    {
        using var tmp = new TestSetup.TempFolder();
        using var outside = new TestSetup.TempFolder();
        outside.Write("fora.bin", new string('x', 5000));
        tmp.Write(@"a\1.bin", new string('x', 100));
        tmp.Write(@"b\2.bin", new string('x', 200));
        CleanupSafetyTests.Junction(Path.Combine(tmp.Path, "link"), outside.Path);

        var root = await DiskService.ScanAsync(tmp.Path, new DiskScanProgress(), CancellationToken.None);
        Assert.Equal(300, root.Size);
        Assert.Equal(2, root.FileCount);

        DiskService.Detach(root.Children.Single(c => c.Name == "b"));
        Assert.Equal(100, root.Size);
        Assert.Equal(1, root.FolderCount);
    }

    [Fact]
    public async Task Pasta_inexistente_da_erro_em_vez_de_zero() =>
        await Assert.ThrowsAsync<DirectoryNotFoundException>(() => DiskService.ScanAsync(@"C:\não existe " + Guid.NewGuid(), new DiskScanProgress(), CancellationToken.None));

    [Theory]
    [InlineData(0, "hoje")]
    [InlineData(1, "1 dia")]
    [InlineData(45, "45 dias")]
    [InlineData(200, "6 meses")]
    [InlineData(800, "2 anos")]
    public void Idade(int days, string expected) => Assert.Equal(expected, FileHit.Age(DateTime.Now.AddDays(-days).AddMinutes(-1)));
}

public class OrphanInspectTests
{
    [Fact]
    public void Pasta_que_nao_pode_ser_lida_nao_e_vazia()
    {
        using var tmp = new TestSetup.TempFolder();
        using var outside = new TestSetup.TempFolder();
        Assert.False(OrphanService.Inspect(tmp.Path, CancellationToken.None).Uncertain); // vazia de verdade

        var info = new DirectoryInfo(Directory.CreateDirectory(Path.Combine(tmp.Path, "negada")).FullName);
        var me = System.Security.Principal.WindowsIdentity.GetCurrent().User!;
        var deny = new System.Security.AccessControl.FileSystemAccessRule(me, System.Security.AccessControl.FileSystemRights.ListDirectory, System.Security.AccessControl.AccessControlType.Deny);
        var sec = info.GetAccessControl();
        sec.AddAccessRule(deny);
        info.SetAccessControl(sec);
        try { Assert.True(OrphanService.Inspect(info.FullName, CancellationToken.None).Uncertain); }
        finally { sec.RemoveAccessRule(deny); info.SetAccessControl(sec); }

        if (CleanupSafetyTests.Junction(Path.Combine(outside.Path, "link"), tmp.Path))
            Assert.True(OrphanService.Inspect(outside.Path, CancellationToken.None).Uncertain);
    }
}

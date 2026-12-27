using System.Windows.Media;
using System.Windows.Media.Imaging;
using LiberaEspaco.Services;
using Xunit;

namespace LiberaEspaco.Tests;

public class SimilarPhotoTests
{
    /// <summary>Cena inventada, igual para a mesma semente em qualquer tamanho.</summary>
    private static string Photo(TestSetup.TempFolder tmp, string name, int seed, int width, int height, int quality = 90, int brighter = 0, double shift = 0)
    {
        var r = new Random(seed);
        var waves = Enumerable.Range(0, 9).Select(_ => (Fx: r.NextDouble() * 9 - 4.5, Fy: r.NextDouble() * 9 - 4.5, P: r.NextDouble() * 6, C: r.Next(3), A: 20 + r.NextDouble() * 35)).ToArray();
        var noise = new Random(1);
        var px = new byte[width * height * 4];
        for (var y = 0; y < height; y++)
            for (var x = 0; x < width; x++)
                for (var c = 0; c < 3; c++)
                {
                    double v = 128 + brighter + noise.Next(-6, 7);
                    foreach (var w in waves) if (w.C == c || w.A > 40) v += w.A * Math.Sin(w.Fx * (x / (double)width + shift) * 3 + w.Fy * y / height * 3 + w.P);
                    px[(y * width + x) * 4 + c] = (byte)Math.Clamp(v, 0, 255);
                }
        var file = Path.Combine(tmp.Path, name);
        using var s = File.Create(file);
        BitmapEncoder encoder = name.EndsWith(".png") ? new PngBitmapEncoder() : new JpegBitmapEncoder { QualityLevel = quality };
        encoder.Frames.Add(BitmapFrame.Create(BitmapSource.Create(width, height, 96, 96, PixelFormats.Bgr32, null, px, width * 4)));
        encoder.Save(s);
        return file;
    }

    [Fact]
    public async Task Junta_a_mesma_foto_em_outro_tamanho_e_qualidade()
    {
        using var tmp = new TestSetup.TempFolder();
        Photo(tmp, "original.jpg", 7, 1200, 800);
        Photo(tmp, "whatsapp.jpg", 7, 600, 400, quality: 45);
        Photo(tmp, "clareada.png", 7, 600, 400, brighter: 5);
        for (var i = 20; i < 32; i++) Photo(tmp, "outra" + i + ".jpg", i, 600, 400);
        File.WriteAllText(Path.Combine(tmp.Path, "quebrada.jpg"), new string('x', 40_000));

        var g = Assert.Single(await SimilarPhotoService.ScanAsync([tmp.Path], true, null, CancellationToken.None));
        Assert.Equal(["clareada.png", "original.jpg", "whatsapp.jpg"], g.Files.Select(f => f.Name).Order());
        Assert.True(g.Files[0] is { Name: "original.jpg", IsBest: true, Width: 1200 });
        Assert.DoesNotContain(g.Files, f => f.IsSelected); // nada vem marcado
        Assert.Empty(await SimilarPhotoService.ScanAsync([Path.Combine(tmp.Path, "nao-existe")], true, null, CancellationToken.None));
    }

    [Fact]
    public void Cenas_diferentes_nunca_se_juntam()
    {
        using var tmp = new TestSetup.TempFolder();
        var signs = Enumerable.Range(100, 40).Select(i => SimilarPhotoService.Read(Photo(tmp, i + ".jpg", i, 240, 210))!.Signature).ToList();
        for (var i = 0; i < signs.Count; i++)
            for (var j = i + 1; j < signs.Count; j++)
                Assert.False(SimilarPhotoService.Similar(signs[i], signs[j], strict: false));
    }

    [Fact]
    public void Imagem_lisa_ou_pequena_fica_de_fora()
    {
        using var tmp = new TestSetup.TempFolder();
        var blank = BitmapSource.Create(300, 300, 96, 96, PixelFormats.Bgr32, null, Enumerable.Repeat((byte)250, 300 * 300 * 4).ToArray(), 1200);
        Assert.Null(SimilarPhotoService.Sign(blank));
        Assert.Null(SimilarPhotoService.Read(Photo(tmp, "icone.png", 3, 128, 128)));
    }

    [Fact]
    public void Sempre_sobra_uma_foto_que_ainda_existe()
    {
        using var tmp = new TestSetup.TempFolder();
        var files = new[] { "a.jpg", "b.jpg" }.Select(n => SimilarPhotoService.Read(Photo(tmp, n, 7, 400, 300))!).ToList();
        var g = Assert.Single(SimilarPhotoService.Group(files, true, CancellationToken.None));
        g.Files[0].IsSelected = true;
        Assert.Equal([g.Files[0]], SimilarPhotoService.SafeToDelete([g]));
        File.Delete(g.Files[1].Path);
        Assert.Empty(SimilarPhotoService.SafeToDelete([g]));
        g.Files[1].IsSelected = true;
        Assert.True(g.AllSelected);
        Assert.Empty(SimilarPhotoService.SafeToDelete([g]));
    }
}

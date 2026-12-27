using System.Text;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using LiberaEspaco.Views;

namespace LiberaEspaco.Services;

/// <summary>
/// --diag render &lt;página&gt; &lt;arquivo.png&gt; [segundos] [largura] [altura] [busca|recolhido|analisar:pasta|comparar]: desenha a janela numa página e salva em PNG,
/// sem mostrar nada na tela (a janela fica fora da área visível e não recebe foco). Usado para conferir a interface.
/// </summary>
public static class RenderDiagnostics
{
    public static async Task RunAsync(string[] args, StringBuilder sb)
    {
        var page = Diagnostics.Arg(args, 0);
        var file = Path.GetFullPath(Diagnostics.Arg(args, 1));
        var seconds = double.TryParse(Diagnostics.Arg(args, 2), System.Globalization.CultureInfo.InvariantCulture, out var s) ? s : 4;
        var window = new MainWindow
        {
            WindowStartupLocation = WindowStartupLocation.Manual, Left = -20000, Top = -20000, ShowInTaskbar = false, ShowActivated = false
        };
        if (double.TryParse(Diagnostics.Arg(args, 3), out var w)) window.Width = w;
        if (double.TryParse(Diagnostics.Arg(args, 4), out var h)) window.Height = h;
        window.Show();
        var shell = (ViewModels.ShellViewModel)window.DataContext;
        if (!shell.Pages.ContainsKey(page)) { sb.AppendLine("página desconhecida: " + page); window.Close(); return; }
        shell.CurrentKey = page;
        if (args.Length > 5)
        {
            if (args[5].StartsWith("busca", StringComparison.Ordinal)) { shell.Search.Show(); shell.Search.Query = args[5][5..].TrimStart(':'); }
            if (args[5] == "recolhido") shell.IsNavCollapsed = true;
            if (args[5] == "comparar" && shell.Pages[page] is ViewModels.InternetViewModel net) { await net.Dns.RefreshAsync(); net.Dns.CompareCommand.Execute(null); }
            if (args[5] == "resumo" && shell.Pages[page] is ViewModels.CleanupViewModel clean)
            {
                var sample = new CleanupResult { BytesFreed = 46_900_000_000, FilesDeleted = 65902, FilesSkipped = 36 };
                foreach (var (c, gb) in clean.Categories.Zip([13.7, 0.002, 0, 2.3, 0, 11.1, 0.5, 3.9, 1.6, 7.6, 5.5])) sample.Items.Add(new(c.Name, c.Glyph, (long)(gb * 1e9), "", false));
                clean.Result = ViewModels.CleanupSummary.Build(sample, TimeSpan.FromSeconds(165), (286_000_000_000, 1_000_000_000_000), (333_000_000_000, 1_000_000_000_000));
            }
            if (args[5] == "conexao" && shell.Pages[page] is ViewModels.InternetViewModel web) web.Check.RunCommand.Execute(null);
            if (args[5].StartsWith("uso:") && shell.Pages[page] is ViewModels.SystemInfoViewModel pc) pc.Kind = Enum.Parse<UsageKind>(args[5][4..]);
            if (args[5].StartsWith("analisar:", StringComparison.Ordinal))
            {
                var folder = args[5]["analisar:".Length..];
                if (shell.Pages[page] is ViewModels.PhotosViewModel photos) { photos.Folders.Clear(); photos.Folders.Add(folder); photos.ScanCommand.Execute(null); }
                if (shell.Pages[page] is ViewModels.DiskViewModel disk) _ = disk.ScanAsync(folder);
                if (shell.Pages[page] is ViewModels.DuplicatesViewModel dupes) { dupes.Folders.Clear(); dupes.Folders.Add(folder); dupes.ScanCommand.Execute(null); }
            }
        }
        await Task.Delay(TimeSpan.FromSeconds(seconds));
        window.UpdateLayout();
        const double scale = 1.25;
        var root = (FrameworkElement)window.Content;
        var visual = new DrawingVisual();
        using (var dc = visual.RenderOpen())
        {
            var rect = new Rect(0, 0, root.ActualWidth, root.ActualHeight);
            dc.DrawRectangle(window.Background, null, rect);
            dc.DrawRectangle(new VisualBrush(root) { Stretch = Stretch.None, AlignmentX = AlignmentX.Left, AlignmentY = AlignmentY.Top }, null, rect);
        }
        var bmp = new RenderTargetBitmap((int)(root.ActualWidth * scale), (int)(root.ActualHeight * scale), 96 * scale, 96 * scale, PixelFormats.Pbgra32);
        bmp.Render(visual);
        var enc = new PngBitmapEncoder();
        enc.Frames.Add(BitmapFrame.Create(bmp));
        await using (var fs = File.Create(file)) enc.Save(fs);
        sb.AppendLine("salvo: " + file);
        if (L.MissingKeys.Count > 0) sb.AppendLine("sem tradução: " + string.Join(" | ", L.MissingKeys));
        window.Close();
    }

    /// <summary>--diag tray "menu.png": mostra o ícone perto do relógio por alguns segundos, abre o menu como o botão direito faria e o desenha.</summary>
    internal static async Task TrayAsync(string file, System.Text.StringBuilder sb)
    {
        using var tray = new TrayMenu(() => { }, () => { }, () => { });
        await Task.Delay(700);
        sb.AppendLine("aceito: " + tray.Icon.IsShown + ", conhecido pelo Windows: " + tray.Icon.IsKnownToWindows());
        tray.Icon.SimulateRightClick();
        await Task.Delay(700);
        if (tray.Menu is not { IsOpen: true } menu) { sb.AppendLine("ERRO: o menu não abriu"); return; }
        sb.AppendLine("itens: " + string.Join(" | ", menu.Items.OfType<System.Windows.Controls.MenuItem>().Select(i => i.Header)));
        var bmp = new RenderTargetBitmap((int)(menu.ActualWidth * 2), (int)(menu.ActualHeight * 2), 192, 192, PixelFormats.Pbgra32);
        bmp.Render(menu);
        var enc = new PngBitmapEncoder();
        enc.Frames.Add(BitmapFrame.Create(bmp));
        await using var fs = File.Create(file);
        enc.Save(fs);
    }
}

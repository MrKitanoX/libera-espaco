using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Threading;
using LiberaEspaco.Models;
using LiberaEspaco.Native;

namespace LiberaEspaco.Views;

/// <summary>O ícone perto do relógio com o espaço livre no texto e o menu.</summary>
public sealed class TrayMenu : IDisposable
{
    private readonly DispatcherTimer _timer = new(DispatcherPriority.Background) { Interval = TimeSpan.FromMinutes(1) };
    private readonly Action _open, _clean, _exit;

    public TrayMenu(Action open, Action clean, Action exit)
    {
        (_open, _clean, _exit) = (open, clean, exit);
        Icon.Opened += open;
        Icon.MenuRequested += ShowMenu;
        _timer.Tick += (_, _) => Icon.SetTip(Tip());
        Icon.SetTip(Tip());
        _timer.Start();
    }

    public TrayIcon Icon { get; } = new();
    internal ContextMenu? Menu { get; private set; }

    /// <summary>Uma linha por disco fixo.</summary>
    public static IReadOnlyList<string> FreeSpace() => DriveInfo.GetDrives().Select(d =>
    {
        try { return d is { DriveType: DriveType.Fixed, IsReady: true } ? L.F("{0} {1} livres", d.Name.TrimEnd('\\'), Format.Bytes(d.AvailableFreeSpace)) : null; }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return null; }
    }).OfType<string>().ToList();

    private static string Tip() => "LiberaEspaço\n" + string.Join("\n", FreeSpace());

    private void ShowMenu()
    {
        var menu = Menu = new ContextMenu { Placement = PlacementMode.MousePoint };
        void Item(string text, string glyph, Action act)
        {
            var item = new MenuItem { Header = text, Icon = glyph };
            item.Click += (_, _) => act();
            menu.Items.Add(item);
        }
        foreach (var line in FreeSpace()) menu.Items.Add(new MenuItem { Header = line, IsEnabled = false });
        menu.Items.Add(new Separator());
        Item(L.T("Abrir o LiberaEspaço"), "\uE8A7", _open);
        Item(L.T("Limpeza rápida"), "\uE74D", _clean);
        menu.Items.Add(new Separator());
        Item(L.T("Sair"), "\uE711", _exit);
        Icon.Focus();
        menu.IsOpen = true;
    }

    public void Dispose()
    {
        _timer.Stop();
        if (Menu is not null) Menu.IsOpen = false;
        Icon.Dispose();
    }
}

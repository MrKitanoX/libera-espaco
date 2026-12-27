using System.Windows.Controls;
using System.Windows.Controls.Primitives;

namespace LiberaEspaco.Views.Controls;

/// <summary>Botão que abre o próprio ContextMenu com um clique. O menu recebe o DataContext do botão (nas listas, o item da linha).</summary>
public sealed class MenuButton : Button
{
    public MenuButton() => ContextMenuOpening += (_, _) => Prepare();

    protected override void OnClick()
    {
        base.OnClick();
        if (Prepare() is { } menu) menu.IsOpen = true;
    }

    private ContextMenu? Prepare()
    {
        if (ContextMenu is not { } menu) return null;
        menu.DataContext = DataContext; // as linhas são recicladas pela virtualização: vale o item de agora
        menu.PlacementTarget = this;
        menu.Placement = PlacementMode.Bottom;
        return menu;
    }
}

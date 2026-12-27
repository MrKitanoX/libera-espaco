namespace LiberaEspaco.Infrastructure;

/// <summary>Item de lista com caixa de seleção: a linha inteira (ou a barra de espaço) marca e desmarca.</summary>
public interface ICheckable
{
    bool IsSelected { get; set; }
    bool CanCheck => true;
}

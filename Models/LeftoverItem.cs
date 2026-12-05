using LiberaEspaco.Infrastructure;

namespace LiberaEspaco.Models;

public enum LeftoverKind { Folder, File, Shortcut, RegistryKey, RegistryValue, Service, ScheduledTask, PathEntry }
public enum Confidence { High, Medium, Low }

public sealed class LeftoverItem : ObservableObject
{
    public LeftoverKind Kind { get; init; }
    /// <summary>Caminho do arquivo/pasta, da chave de registro, nome do serviço, nome da tarefa ou segmento do PATH.</summary>
    public string Path { get; init; } = "";
    /// <summary>Para RegistryValue: nome do valor. Para PathEntry: chave do registro onde está o PATH.</summary>
    public string ValueName { get; init; } = "";
    public string Reason { get; init; } = "";
    public Confidence Confidence { get; init; }
    public long SizeBytes { get; set; }
    /// <summary>Programa a que o resquício pertence (preenchido na desinstalação em lote).</summary>
    public string Owner { get; set; } = "";

    private bool _isSelected;
    public bool IsSelected { get => _isSelected; set => Set(ref _isSelected, value); }

    private string _status = "";
    public string Status { get => _status; set { if (Set(ref _status, value)) OnPropertyChanged(nameof(IsDone)); } }

    /// <summary>Já removido, enviado para a Lixeira ou agendado para a reinicialização.</summary>
    public bool IsDone => Status.Length > 0 && (Status == L.T("Removido") || Status == L.T("Movido para a Lixeira") || Status.StartsWith(L.T("Agendado"), StringComparison.Ordinal));

    private bool _failed;
    public bool Failed { get => _failed; set => Set(ref _failed, value); }

    public string Display => Kind switch
    {
        LeftoverKind.RegistryValue => Path + "  →  " + (ValueName.Length == 0 ? L.T("(Padrão)") : ValueName),
        LeftoverKind.PathEntry => L.T("PATH: ") + Path,
        _ => Path
    };

    public string KindText => Kind switch
    {
        LeftoverKind.Folder => L.T("Pasta"),
        LeftoverKind.File => L.T("Arquivo"),
        LeftoverKind.Shortcut => L.T("Atalho"),
        LeftoverKind.RegistryKey => L.T("Chave de registro"),
        LeftoverKind.RegistryValue => L.T("Valor de registro"),
        LeftoverKind.Service => L.T("Serviço"),
        LeftoverKind.ScheduledTask => L.T("Tarefa agendada"),
        LeftoverKind.PathEntry => L.T("Variável PATH"),
        _ => Kind.ToString()
    };

    public string SizeText => SizeBytes > 0 ? Format.Bytes(SizeBytes) : "";
    public string Key => (Kind + "|" + Path + "|" + ValueName).ToLowerInvariant();
}

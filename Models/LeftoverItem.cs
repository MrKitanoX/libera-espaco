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

    private bool _isSelected;
    public bool IsSelected { get => _isSelected; set => Set(ref _isSelected, value); }

    private string _status = "";
    public string Status { get => _status; set => Set(ref _status, value); }

    private bool _failed;
    public bool Failed { get => _failed; set => Set(ref _failed, value); }

    public string Display => Kind switch
    {
        LeftoverKind.RegistryValue => Path + "  →  " + (ValueName.Length == 0 ? "(Padrão)" : ValueName),
        LeftoverKind.PathEntry => "PATH: " + Path,
        _ => Path
    };

    public string KindText => Kind switch
    {
        LeftoverKind.Folder => "Pasta",
        LeftoverKind.File => "Arquivo",
        LeftoverKind.Shortcut => "Atalho",
        LeftoverKind.RegistryKey => "Chave de registro",
        LeftoverKind.RegistryValue => "Valor de registro",
        LeftoverKind.Service => "Serviço",
        LeftoverKind.ScheduledTask => "Tarefa agendada",
        LeftoverKind.PathEntry => "Variável PATH",
        _ => Kind.ToString()
    };

    public string SizeText => SizeBytes > 0 ? Format.Bytes(SizeBytes) : "";
    public string Key => (Kind + "|" + Path + "|" + ValueName).ToLowerInvariant();
}

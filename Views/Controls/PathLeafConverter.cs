using System.Globalization;
using System.Windows.Data;

namespace LiberaEspaco.Views.Controls;

/// <summary>"C:\Users\Ana\Downloads" → "Downloads". A raiz da unidade continua inteira.</summary>
public sealed class PathLeafConverter : IValueConverter
{
    private static readonly (Environment.SpecialFolder Folder, string Name)[] Known =
    [
        (Environment.SpecialFolder.MyDocuments, "Documentos"), (Environment.SpecialFolder.MyPictures, "Imagens"), (Environment.SpecialFolder.MyVideos, "Vídeos"),
        (Environment.SpecialFolder.MyMusic, "Músicas"), (Environment.SpecialFolder.Desktop, "Área de trabalho"),
    ];

    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture)
    {
        var path = value as string ?? "";
        foreach (var (folder, name) in Known)
            if (path.Equals(Environment.GetFolderPath(folder), StringComparison.OrdinalIgnoreCase)) return L.T(name);
        var leaf = Path.GetFileName(path.TrimEnd('\\'));
        return leaf.Length > 0 ? leaf : path;
    }

    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) => throw new NotSupportedException();
}

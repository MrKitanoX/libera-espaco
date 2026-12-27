using System.Windows;
using Microsoft.Win32;

namespace LiberaEspaco.Services;

/// <summary>
/// Tema claro ou escuro. A paleta fica em Themes/Palette.Dark.xaml ou Themes/Palette.Light.xaml (mesmas chaves) e os
/// estilos em Themes/Styles.xaml. A paleta é carregada antes dos estilos, que a usam por StaticResource; por isso
/// mudar o tema exige reiniciar o app.
/// </summary>
public static class ThemeService
{
    public static bool IsLight { get; private set; }
    private static bool _loaded;

    /// <summary>AppsUseLightTheme = 1 em HKCU\...\Themes\Personalize.</summary>
    public static bool WindowsUsesLightTheme()
    {
        try
        {
            using var k = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize");
            return k?.GetValue("AppsUseLightTheme") is int v && v == 1;
        }
        catch { return false; }
    }

    public static bool Resolve(string setting) => setting switch
    {
        "light" => true,
        "dark" => false,
        _ => WindowsUsesLightTheme()
    };

    /// <summary>Chamar uma vez, antes de criar a primeira janela.</summary>
    public static void Apply(string setting)
    {
        if (_loaded || Application.Current is null) return;
        _loaded = true;
        IsLight = Resolve(setting);
        var merged = Application.Current.Resources.MergedDictionaries;
        merged.Add(new ResourceDictionary { Source = new Uri("pack://application:,,,/Themes/Palette." + (IsLight ? "Light" : "Dark") + ".xaml") });
        // as transições ficam instantâneas se os efeitos de animação estão desligados no Windows
        merged.Add(new ResourceDictionary { ["FastDuration"] = new Duration(TimeSpan.FromMilliseconds(SystemParameters.ClientAreaAnimation ? 110 : 0)) });
        merged.Add(new ResourceDictionary { Source = new Uri("pack://application:,,,/Themes/Styles.xaml") });
        Log.Info("Tema " + (IsLight ? "claro" : "escuro") + " aplicado.");
    }
}

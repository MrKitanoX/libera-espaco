using LiberaEspaco.Infrastructure;
using LiberaEspaco.Services;
using LiberaEspaco.Views;

namespace LiberaEspaco.ViewModels;

/// <summary>Botão "Nunca sugerir" das listas: confirma e grava a exceção.</summary>
public static class ExclusionPrompt
{
    public static bool Confirm(string path, string source)
    {
        if (string.IsNullOrWhiteSpace(path)) return false;
        if (!ConfirmDialog.Ask("exclusions.add", L.T("Nunca sugerir"),
                L.F("O LiberaEspaço nunca mais vai sugerir \"{0}\", nem nada dentro dele, para remoção ou limpeza.", path) + "\n\n" +
                L.T("Nada é apagado. Dá para desfazer em Configurações > Exceções."), L.T("Nunca sugerir"))) return false;
        ExclusionService.Add(path, source);
        AppStatus.Set(L.F("\"{0}\" não será mais sugerido.", path));
        return true;
    }
}

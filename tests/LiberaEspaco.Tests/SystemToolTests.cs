using LiberaEspaco.Services;
using Xunit;

namespace LiberaEspaco.Tests;

public class SystemToolTests
{
    [Theory]
    [InlineData("reg.exe", @"System32\reg.exe")]
    [InlineData("dism", @"System32\dism.exe")]
    [InlineData("powershell.exe", @"System32\WindowsPowerShell\v1.0\powershell.exe")]
    [InlineData("explorer.exe", "explorer.exe")]
    public void Ferramenta_do_Windows_vira_caminho_completo(string name, string relative)
        => Assert.Equal(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), relative), ProcessUtil.SystemTool(name), ignoreCase: true);

    [Theory]
    [InlineData(@"C:\Program Files\App\unins000.exe")]
    [InlineData("programa-que-nao-existe.exe")]
    public void Caminho_completo_ou_desconhecido_nao_muda(string file) => Assert.Equal(file, ProcessUtil.SystemTool(file));
}

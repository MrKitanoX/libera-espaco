using System.Text.Json;
using LiberaEspaco.Services;
using Xunit;

namespace LiberaEspaco.Tests;

public class UpdateCheckTests
{
    [Theory]
    [InlineData("v1.3.0", "1.3.0")]
    [InlineData("V1.3.0", "1.3.0")]
    [InlineData("1.3", "1.3.0")]
    [InlineData(" 1.3.0-beta+abc ", "1.3.0")]
    [InlineData("1.10.2", "1.10.2")]
    public void ParseVersion_aceita_formatos_de_tag(string tag, string expected) =>
        Assert.Equal(Version.Parse(expected), UpdateCheckService.ParseVersion(tag));

    [Theory]
    [InlineData("")]
    [InlineData("versão nova")]
    [InlineData("v")]
    public void ParseVersion_rejeita_texto_invalido(string tag) => Assert.Null(UpdateCheckService.ParseVersion(tag));

    [Theory]
    [InlineData("1.3.0", "1.2.0", true)]
    [InlineData("1.10.0", "1.9.9", true)]
    [InlineData("1.2.0", "1.2.0", false)]
    [InlineData("1.2.0", "1.2.0.7", false)] // a revisão do assembly não conta
    [InlineData("1.2", "1.2.0", false)]
    [InlineData("1.1.9", "1.2.0", false)]
    public void IsNewer_compara_major_minor_build(string latest, string current, bool expected) =>
        Assert.Equal(expected, UpdateCheckService.IsNewer(Version.Parse(latest), Version.Parse(current)));

    private const string Hash = "0123456789abcdef0123456789abcdef0123456789abcdef0123456789abcdef";

    [Fact]
    public void ExpectedHash_le_formato_sha256sum()
    {
        var sums = Hash.ToUpperInvariant() + "  LiberaEspaco-Portable-1.3.0.zip\r\n" + Hash + " *LiberaEspaco-Setup-1.3.0.exe\n";
        Assert.Equal(Hash, UpdateCheckService.ExpectedHash(sums, "liberaespaco-setup-1.3.0.exe"));
        Assert.Equal(Hash.ToUpperInvariant(), UpdateCheckService.ExpectedHash(sums, "LiberaEspaco-Portable-1.3.0.zip"));
    }

    [Fact]
    public void ExpectedHash_ignora_linhas_invalidas()
    {
        Assert.Null(UpdateCheckService.ExpectedHash("abc  LiberaEspaco-Setup-1.3.0.exe", "LiberaEspaco-Setup-1.3.0.exe"));
        Assert.Null(UpdateCheckService.ExpectedHash(Hash + "  outro.exe", "LiberaEspaco-Setup-1.3.0.exe"));
        Assert.Null(UpdateCheckService.ExpectedHash("", "LiberaEspaco-Setup-1.3.0.exe"));
    }

    private static ReleaseInfo? Parse(string json)
    {
        using var doc = JsonDocument.Parse(json);
        return UpdateCheckService.Parse(doc.RootElement);
    }

    [Fact]
    public void Parse_le_release_do_github()
    {
        var r = Parse("""
        {
          "tag_name": "v1.3.0", "name": "LiberaEspaço 1.3.0", "body": "Novidades",
          "html_url": "https://github.com/MrKitanoX/libera-espaco/releases/tag/v1.3.0",
          "draft": false, "prerelease": false,
          "assets": [
            { "name": "LiberaEspaco-Portable-1.3.0.zip", "size": 10, "browser_download_url": "https://x/portable.zip" },
            { "name": "LiberaEspaco-Setup-1.3.0.exe", "size": 12345, "browser_download_url": "https://x/setup.exe" },
            { "name": "SHA256SUMS.txt", "size": 200, "browser_download_url": "https://x/sums.txt" }
          ]
        }
        """);
        Assert.NotNull(r);
        Assert.Equal(new Version(1, 3, 0), r!.Version);
        Assert.Equal("LiberaEspaço 1.3.0", r.Name);
        Assert.Equal("Novidades", r.Notes);
        Assert.Equal("https://x/setup.exe", r.SetupUrl);
        Assert.Equal(12345, r.SetupSize);
        Assert.Equal("https://x/sums.txt", r.SumsUrl);
    }

    [Theory]
    [InlineData("""{ "tag_name": "v2.0.0", "draft": true }""")]
    [InlineData("""{ "tag_name": "v2.0.0", "prerelease": true }""")]
    [InlineData("""{ "tag_name": "nightly" }""")]
    [InlineData("""{ }""")]
    public void Parse_ignora_rascunho_previa_e_tag_invalida(string json) => Assert.Null(Parse(json));

    [Fact]
    public void Parse_sem_assets_nao_tem_setup()
    {
        var r = Parse("""{ "tag_name": "1.4.0" }""");
        Assert.NotNull(r);
        Assert.Null(r!.SetupUrl);
        Assert.Null(r.SumsUrl);
        Assert.Contains("/releases/latest", r.PageUrl);
    }
}

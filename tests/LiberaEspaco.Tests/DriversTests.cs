using LiberaEspaco.Services;
using Xunit;

namespace LiberaEspaco.Tests;

public class DriversTests
{
    private const string Media = "{4d36e96c-e325-11ce-bfc1-08002be10318}";
    private const string Display = "{4d36e968-e325-11ce-bfc1-08002be10318}";
    private const string Scsi = "{4d36e97b-e325-11ce-bfc1-08002be10318}";

    private static DriverPackage Pkg(int n, string version, string date, string inf = "nvhda.inf", string provider = "NVIDIA Corporation", string cls = "MEDIA", string guid = Media,
        string arch = "amd64", bool? boot = false) => new()
    {
        PublishedName = "oem" + n + ".inf", OriginalName = inf, Provider = provider, ClassName = cls, ClassGuid = guid, Signer = "Microsoft Windows Hardware Compatibility Publisher",
        Version = Version.Parse(version), Date = DateTime.Parse(date, System.Globalization.CultureInfo.InvariantCulture),
        StoreFolder = @"C:\Windows\System32\DriverStore\FileRepository\" + inf + "_" + arch + "_" + n.ToString("x16"), SizeBytes = 1000, BootStart = boot
    };

    private static DriverUsage Usage(params string[] installed)
    {
        var u = new DriverUsage { RegistryChecked = true, DevicesChecked = true };
        foreach (var i in installed) u.InstalledInfs.Add(i);
        return u;
    }

    private static readonly DriverPackage Old = Pkg(4, "1.4.5.7", "2026-07-22");
    private static readonly DriverPackage New = Pkg(11, "1.4.6.6", "2026-08-25");

    private static DriverDecision Of(DriverPackage p, DriverUsage usage, params DriverPackage[] others)
        => DriverRules.Evaluate([p, .. others], usage)[0];

    // ------------------------------------------------------------------------------------------------ regras

    [Fact]
    public void Versao_antiga_sem_uso_e_oferecida_e_marcada()
    {
        var d = Of(Old, Usage("oem11.inf"), New);
        Assert.True(d.IsRecommended);
        Assert.Equal("oem11.inf", d.Kept!.PublishedName);
    }

    [Fact]
    public void A_mais_nova_nunca_e_oferecida_mesmo_sem_uso()
    {
        Assert.Equal(DriverReason.NoNewerVersion, Of(New, Usage(), Old).Reason);
        Assert.Equal(DriverReason.NoNewerVersion, Of(New, Usage("oem4.inf"), Old).Reason);
    }

    [Theory]
    [InlineData("oem4.inf")]
    [InlineData("OEM4.INF")]
    public void Em_uso_fica(string inf) => Assert.Equal(DriverReason.InUse, Of(Old, Usage(inf, "oem11.inf"), New).Reason);

    [Fact]
    public void Pasta_citada_por_servico_ou_impressora_conta_como_uso()
    {
        var u = Usage("oem11.inf");
        u.PackageIds.Add(Old.PackageId.ToUpperInvariant());
        Assert.Equal(DriverReason.InUse, Of(Old, u, New).Reason);
    }

    [Fact]
    public void Preferido_por_um_dispositivo_fica()
    {
        var u = Usage("oem11.inf");
        u.PreferredInfs.Add("oem4.inf");
        Assert.Equal(DriverReason.Preferred, Of(Old, u, New).Reason);
    }

    [Fact]
    public void Sem_ler_o_registro_nada_e_oferecido()
    {
        var u = Usage("oem11.inf");
        u.RegistryChecked = false;
        Assert.All(DriverRules.Evaluate([Old, New], u), d => Assert.False(d.IsOffered));
    }

    [Fact]
    public void Sem_a_lista_de_dispositivos_oferece_desmarcado()
    {
        var u = Usage("oem11.inf");
        u.DevicesChecked = false;
        var d = Of(Old, u, New);
        Assert.True(d.IsOffered);
        Assert.False(d.IsRecommended);
        Assert.Contains(DriverDoubt.DevicesNotChecked, d.Doubts);
    }

    [Fact]
    public void Substituta_sem_uso_deixa_desmarcado()
    {
        var d = Of(Old, Usage(), New);
        Assert.Equal([DriverDoubt.ReplacementNotInUse], d.Doubts);
        Assert.False(d.IsRecommended);
    }

    [Fact]
    public void Fica_a_que_esta_em_uso_mesmo_havendo_outra_mais_nova()
    {
        var newest = Pkg(12, "1.5.0.0", "2026-10-01");
        var all = DriverRules.Evaluate([Old, New, newest], Usage("oem11.inf"));
        Assert.Equal("oem11.inf", all[0].Kept!.PublishedName);
        Assert.Equal([true, false, false], all.Select(d => d.IsOffered));
    }

    [Fact]
    public void Inf_fornecedor_classe_ou_arquitetura_diferentes_nao_sao_o_mesmo_driver()
    {
        DriverPackage[] others =
        [
            Pkg(11, "1.4.6.6", "2026-08-25", inf: "nvhdag.inf"),
            Pkg(11, "1.4.6.6", "2026-08-25", provider: "NVIDIA"),
            Pkg(11, "1.4.6.6", "2026-08-25", cls: "Display", guid: Display),
            Pkg(11, "1.4.6.6", "2026-08-25", arch: "x86")
        ];
        foreach (var o in others) Assert.Equal(DriverReason.NoNewerVersion, Of(Old, Usage("oem11.inf"), o).Reason);
    }

    [Fact]
    public void Fornecedor_ignora_maiusculas_e_espacos_repetidos()
        => Assert.True(Of(Old, Usage("oem11.inf"), Pkg(11, "1.4.6.6", "2026-08-25", provider: " nvidia  corporation ")).IsOffered);

    [Fact]
    public void Data_e_versao_em_desacordo_nao_oferece_nenhum_dos_dois()
    {
        var a = Pkg(4, "2.0.0.0", "2026-01-01");
        var b = Pkg(11, "1.0.0.0", "2026-06-01");
        Assert.All(DriverRules.Evaluate([a, b], Usage()), d => Assert.Equal(DriverReason.UncertainOrder, d.Reason));
    }

    [Fact]
    public void Copias_iguais_ficam()
        => Assert.All(DriverRules.Evaluate([Old, Old with { PublishedName = "oem5.inf" }], Usage()), d => Assert.Equal(DriverReason.UncertainOrder, d.Reason));

    [Theory]
    [InlineData("SCSIAdapter", Scsi)]
    [InlineData("Outra", Scsi)]
    [InlineData("scsiadapter", Media)]
    [InlineData("Firmware", "{f2e7dd72-6468-4e36-b6f1-6488f42c1b52}")]
    [InlineData("AntiVirus", "{b1d1a169-c54f-4379-81db-bee7d88d7454}")]
    public void Classes_criticas_ficam(string cls, string guid)
        => Assert.Equal(DriverReason.CriticalClass, Of(Pkg(4, "1.0.0.0", "2025-01-01", cls: cls, guid: guid), Usage("oem11.inf"), Pkg(11, "2.0.0.0", "2026-01-01", cls: cls, guid: guid)).Reason);

    [Theory]
    [InlineData("Extension", "{e2f84ce7-8efa-411c-aa69-97454ca4cb57}")]
    [InlineData("SoftwareComponent", "{5c4c3332-344d-483c-8739-259e934c9cc8}")]
    [InlineData("Qualquer", "{E2F84CE7-8EFA-411C-AA69-97454CA4CB57}")]
    public void Extensoes_e_componentes_ficam(string cls, string guid)
        => Assert.Equal(DriverReason.ExtensionOrComponent, Of(Pkg(4, "1.0.0.0", "2025-01-01", cls: cls, guid: guid), Usage("oem11.inf"), Pkg(11, "2.0.0.0", "2026-01-01", cls: cls, guid: guid)).Reason);

    [Fact]
    public void ExtensionId_basta_para_ficar()
        => Assert.Equal(DriverReason.ExtensionOrComponent, Of(Old with { ExtensionId = "{ca3c3d7d-4746-4354-91ba-b961456abb4e}" }, Usage("oem11.inf"), New).Reason);

    [Theory]
    [InlineData("Microsoft")]
    [InlineData("Microsoft Corporation")]
    [InlineData("XBOX")]
    public void Microsoft_fica(string provider)
        => Assert.Equal(DriverReason.Microsoft, Of(Old with { Provider = provider }, Usage("oem11.inf"), New with { Provider = provider }).Reason);

    [Fact]
    public void Driver_de_inicializacao_fica_e_inicio_desconhecido_vem_desmarcado()
    {
        Assert.Equal(DriverReason.BootStart, Of(Old with { BootStart = true }, Usage("oem11.inf"), New).Reason);
        Assert.Equal([DriverDoubt.UnknownStart], Of(Old with { BootStart = null }, Usage("oem11.inf"), New).Doubts);
    }

    [Theory]
    [InlineData("System", DriverDoubt.SensitiveClass)]
    [InlineData("Printer", DriverDoubt.SensitiveClass)]
    [InlineData("ClasseDoFabricante", DriverDoubt.UnknownClass)]
    public void Classes_sensiveis_ou_desconhecidas_vem_desmarcadas(string cls, DriverDoubt doubt)
        => Assert.Equal([doubt], Of(Old with { ClassName = cls }, Usage("oem11.inf"), New with { ClassName = cls }).Doubts);

    [Fact]
    public void Dados_incompletos_ficam_e_nao_servem_de_substituta()
    {
        DriverPackage[] broken(DriverPackage p) =>
        [
            p with { Version = null }, p with { Date = null }, p with { Provider = "" }, p with { ClassGuid = "" }, p with { StoreFolder = "" },
            p with { StoreFolder = @"C:\Windows\System32\DriverStore\FileRepository\outro.inf_amd64_0000000000000001" }
        ];
        Assert.All(broken(Old), p => Assert.Equal(DriverReason.IncompleteData, Of(p, Usage("oem11.inf"), New).Reason));
        Assert.All(broken(New), p => Assert.False(Of(Old, Usage("oem11.inf"), p).IsOffered));
    }

    [Fact]
    public void Nome_publicado_repetido_fica()
        => Assert.All(DriverRules.Evaluate([Old, New with { PublishedName = "oem4.inf" }], Usage()), d => Assert.Equal(DriverReason.InvalidName, d.Reason));

    [Theory]
    [InlineData("oem0.inf", true)]
    [InlineData("OEM123.INF", true)]
    [InlineData("oem1.inf\n", false)]
    [InlineData("oem1.inf /force", false)]
    [InlineData(@"..\oem1.inf", false)]
    [InlineData("oem*.inf", false)]
    [InlineData("*", false)]
    [InlineData("oem.inf", false)]
    [InlineData("oem1xinf", false)]
    [InlineData("oem١.inf", false)]
    [InlineData("nvhda.inf", false)]
    [InlineData("", false)]
    [InlineData(null, false)]
    public void Nome_publicado_e_validado(string? name, bool ok) => Assert.Equal(ok, DriverRules.IsValidPublishedName(name));

    /// <summary>Combinações sorteadas (semente fixa): nada em uso, mais novo ou crítico pode sair, e sempre sobra uma versão mais nova.</summary>
    [Fact]
    public void Invariantes_em_combinacoes_sorteadas()
    {
        var rnd = new Random(20261227);
        var offered = 0;
        for (var round = 0; round < 3000; round++)
        {
            var packages = Enumerable.Range(1, rnd.Next(2, 9)).Select(n =>
            {
                var scsi = rnd.Next(5) == 0;
                return Pkg(n, rnd.Next(1, 4) + "." + rnd.Next(3) + ".0.0", "2026-0" + rnd.Next(1, 5) + "-01", inf: rnd.Next(3) == 0 ? "b.inf" : "a.inf",
                    cls: scsi ? "SCSIAdapter" : "MEDIA", guid: scsi ? Scsi : Media, boot: rnd.Next(6) == 0 ? true : false);
            }).ToList();
            var usage = Usage(packages.Where(_ => rnd.Next(3) == 0).Select(p => p.PublishedName).ToArray());
            var decisions = DriverRules.Evaluate(packages, usage);
            var staying = decisions.Where(d => !d.IsOffered).Select(d => d.Package).ToList();
            foreach (var d in decisions.Where(d => d.IsOffered))
            {
                offered++;
                Assert.False(usage.IsInstalled(d.Package));
                Assert.Equal("MEDIA", d.Package.ClassName);
                Assert.False(d.Package.BootStart);
                Assert.Contains(staying, s => s.OriginalName == d.Package.OriginalName && s.ClassGuid == d.Package.ClassGuid && DriverRules.IsNewer(s, d.Package));
                Assert.Contains(d.Kept!, staying);
            }
        }
        Assert.True(offered > 500);
    }

    [Fact]
    public void Remocao_confere_se_o_oemNN_ainda_e_o_mesmo_pacote()
    {
        Assert.True(DriverRules.StillOffered(Old, DriverRules.Evaluate([Old, New], Usage("oem11.inf"))));
        Assert.False(DriverRules.StillOffered(Old, DriverRules.Evaluate([Old, New], Usage("oem4.inf"))));
        Assert.False(DriverRules.StillOffered(Old, DriverRules.Evaluate([New], Usage())));
        // o mesmo número reaproveitado por outro pacote
        var reused = Pkg(4, "1.0.0.0", "2020-01-01");
        reused = reused with { StoreFolder = reused.StoreFolder.Replace("0004", "00ff") };
        Assert.False(DriverRules.StillOffered(Old, DriverRules.Evaluate([reused, New], Usage("oem11.inf"))));
    }

    // ------------------------------------------------------------------------------------------------ análise

    private const string DriversXml = """
        <?xml version="1.0" encoding="utf-8"?>
        <PnpUtil Version="10.0.26300" Command="/enum-drivers /format xml">
            <Driver DriverName="oem4.inf">
                <OriginalName>nvhda.inf</OriginalName>
                <ProviderName>NVIDIA Corporation</ProviderName>
                <ClassName>MEDIA</ClassName>
                <ClassGuid>{4d36e96c-e325-11ce-bfc1-08002be10318}</ClassGuid>
                <DriverVersion>07/22/2026 1.4.5.7</DriverVersion>
                <SignerName>Microsoft Windows Hardware Compatibility Publisher</SignerName>
            </Driver>
            <Driver DriverName="oem34.inf">
                <OriginalName>ext.inf</OriginalName>
                <ProviderName>Fabricação &amp; Cia</ProviderName>
                <ClassName>Extension</ClassName>
                <ExtensionId>{ca3c3d7d-4746-4354-91ba-b961456abb4e}</ExtensionId>
            </Driver>
        </PnpUtil>
        """;

    [Fact]
    public void Le_a_lista_de_pacotes()
    {
        var list = DriverParsing.ParseDrivers("\uFEFF" + DriversXml)!;
        Assert.Equal(2, list.Count);
        Assert.Equal(("oem4.inf", "nvhda.inf", new DateTime(2026, 7, 22), new Version(1, 4, 5, 7)), (list[0].PublishedName, list[0].OriginalName, list[0].Date!.Value, list[0].Version!));
        Assert.Equal("Fabricação & Cia", list[1].Provider);
        Assert.NotEqual("", list[1].ExtensionId);
        Assert.Null(list[1].Version);
    }

    [Theory]
    [InlineData("")]
    [InlineData("Utilitário PnP da Microsoft\r\nComandos:")]
    [InlineData("<Outro/>")]
    [InlineData("<PnpUtil><Driver")]
    [InlineData("<!DOCTYPE x [<!ENTITY a \"b\">]><PnpUtil/>")]
    public void Saida_que_nao_e_o_xml_esperado_devolve_null(string text)
    {
        Assert.Null(DriverParsing.ParseDrivers(text));
        Assert.False(DriverParsing.ParseDevices(text, new DriverUsage()));
    }

    [Fact]
    public void Le_dispositivos_inclusive_desconectados_e_extensoes()
    {
        const string xml = """
            <PnpUtil>
              <Device InstanceId="A"><DeviceDescription>Áudio</DeviceDescription><Status>Started</Status><DriverName>oem11.inf</DriverName>
                <ExtensionDriverNames><DriverName>oem40.inf</DriverName></ExtensionDriverNames>
                <MatchingDrivers>
                  <DriverName DriverName="oem11.inf"><Status>BestRanked/Installed</Status></DriverName>
                  <DriverName DriverName="oem4.inf"><Status>Outranked</Status></DriverName>
                  <DriverName DriverName="oem41.inf"><Status>BestRanked/Installed/Extension</Status></DriverName>
                </MatchingDrivers></Device>
              <Device InstanceId="B"><Status>Disconnected</Status><DriverName>oem7.inf</DriverName></Device>
              <Device InstanceId="C"><Status>Disconnected</Status><DriverName>monitor.inf</DriverName>
                <MatchingDrivers>
                  <DriverName DriverName="oem18.inf"><Status>BestRanked</Status></DriverName>
                  <DriverName DriverName="oem19.inf"><Status>EstadoNovo</Status></DriverName>
                  <DriverName DriverName="oem20.inf"><Status>Outranked/Installed</Status></DriverName>
                </MatchingDrivers></Device>
            </PnpUtil>
            """;
        var u = new DriverUsage();
        Assert.True(DriverParsing.ParseDevices(xml, u));
        Assert.Equal(["monitor.inf", "oem11.inf", "oem20.inf", "oem40.inf", "oem41.inf", "oem7.inf"], u.InstalledInfs.Order(StringComparer.Ordinal));
        Assert.Equal(["oem18.inf", "oem19.inf"], u.PreferredInfs.Order(StringComparer.Ordinal));
        Assert.Equal("Áudio", u.DeviceNames["oem11.inf"]);
        Assert.False(DriverParsing.ParseDevices("<PnpUtil/>", new DriverUsage()));
    }

    [Theory]
    [InlineData("07/08/2026 1.4.5.7", "2026-07-08", "1.4.5.7")]
    [InlineData("7/8/2026,1.4", "2026-07-08", "1.4.0.0")]
    [InlineData("07-08-2026, 32.0.16.1088", "2026-07-08", "32.0.16.1088")]
    [InlineData("22/07/2026 1.0", null, "1.0.0.0")]
    [InlineData("07/08/2026", "2026-07-08", null)]
    [InlineData("07/08/2026 1.x.3", "2026-07-08", null)]
    [InlineData("07/08/2026 1.2.3.4.5", "2026-07-08", null)]
    [InlineData("", null, null)]
    [InlineData(null, null, null)]
    public void Data_e_versao(string? text, string? date, string? version)
    {
        var (d, v) = DriverParsing.ParseDriverVersion(text);
        Assert.Equal(date, d?.ToString("yyyy-MM-dd"));
        Assert.Equal(version, v?.ToString());
    }

    [Theory]
    [InlineData("StartType = 3 ; SERVICE_DEMAND_START", false)]
    [InlineData("StartType=0", true)]
    [InlineData("  starttype = 0x0 ; boot", true)]
    [InlineData("StartType = 3\r\nStartType = 0x00000000", true)]
    [InlineData("StartType = %SERVICE_BOOT_START%\r\n[Strings]\r\nSERVICE_BOOT_START = 0x0", true)]
    [InlineData("StartType = %SERVICE_DEMAND_START%\r\n[Strings]\r\nSERVICE_DEMAND_START = 3 ; manual", false)]
    [InlineData("StartType = %Sumiu%", null)]
    [InlineData("; StartType = 0", false)]
    [InlineData("[Version]", false)]
    public void Inicio_do_servico_no_inf(string inf, bool? expected) => Assert.Equal(expected, DriverParsing.HasBootStart(inf));

    [Theory]
    [InlineData("[Version]\r\nDriverVer = 07/22/2026,1.4.5.7 ; data", "07/22/2026,1.4.5.7")]
    [InlineData("DriverVer=07/22/2026,1.0\r\nDriverVer=07/23/2026,1.1", "")]
    [InlineData("[Version]", "")]
    public void DriverVer_do_inf(string inf, string expected) => Assert.Equal(expected, DriverParsing.DriverVerLine(inf));

    [Theory]
    [InlineData(@"\SystemRoot\System32\DriverStore\FileRepository\nv.inf_amd64_00ff\a.sys", "nv.inf_amd64_00ff")]
    [InlineData(@"""C:\WINDOWS\system32\driverstore\filerepository\nv.inf_amd64_00ff\sub\b.exe"" -arg", "nv.inf_amd64_00ff")]
    [InlineData(@"System32\drivers\a.sys", "")]
    [InlineData(null, "")]
    public void Pasta_do_pacote_num_caminho(string? path, string expected) => Assert.Equal(expected, DriverParsing.PackageIdFromPath(path));

    // ------------------------------------------------------------------------------------------------ backup e remoção (pnputil simulado)

    [Fact]
    public void Comandos_nao_forcam_nem_aceitam_nome_estranho()
    {
        Assert.Equal(["/delete-driver", "oem4.inf"], DriverStoreService.DeleteArguments("OEM4.inf"));
        Assert.Equal(["/export-driver", "oem4.inf", @"C:\a b"], DriverStoreService.ExportArguments("oem4.inf", @"C:\a b"));
        Assert.Throws<ArgumentException>(() => DriverStoreService.DeleteArguments("oem4.inf /force"));
        Assert.Throws<ArgumentException>(() => DriverStoreService.ExportArguments("*", @"C:\x"));
    }

    private sealed class Fake(TestSetup.TempFolder tmp)
    {
        public readonly List<string> Commands = [];
        public int ExportCode, DeleteCode;
        public Action<string>? Damage;
        public readonly DriverPackage Package = Old with { StoreFolder = Path.Combine(tmp.Path, "store") };
        public readonly BackupSession Session = new(Path.Combine(tmp.Path, "backup"), "Drivers");

        public Task<DriverRemoval> Remove()
        {
            tmp.Write(@"store\nvhda.inf", "[Version]");
            tmp.Write(@"store\nvhda.pnf", "cache");
            tmp.Write(@"store\sub\nvhda64v.sys", "binario");
            return DriverStoreService.RemoveAsync(Package, Session, args =>
            {
                Commands.Add(args[0]);
                if (args[0] != "/export-driver") return Task.FromResult((DeleteCode, ""));
                foreach (var f in new[] { "nvhda.inf", @"sub\nvhda64v.sys" })
                {
                    Directory.CreateDirectory(Path.GetDirectoryName(Path.Combine(args[2], f))!);
                    File.Copy(Path.Combine(Package.StoreFolder, f), Path.Combine(args[2], f));
                }
                Damage?.Invoke(args[2]);
                return Task.FromResult((ExportCode, ""));
            });
        }
    }

    [Theory]
    [InlineData(0, false)]
    [InlineData(3010, true)]
    public async Task Remove_so_depois_do_backup_e_registra_no_manifesto(int code, bool restart)
    {
        using var tmp = new TestSetup.TempFolder();
        var f = new Fake(tmp) { DeleteCode = code };
        var r = await f.Remove();
        Assert.True(r.Ok);
        Assert.Equal(restart, r.NeedsRestart);
        Assert.Equal(["/export-driver", "/delete-driver"], f.Commands);
        var entry = Assert.Single(f.Session.Manifest.Items);
        Assert.True(File.Exists(Path.Combine(f.Session.Folder, entry.File)));
        Assert.True(File.Exists(Path.Combine(f.Session.Folder, "manifest.json")));
        Assert.True(File.Exists(Path.Combine(f.Session.Folder, "LEIA-ME.txt")));
    }

    [Fact]
    public async Task Backup_com_erro_ou_incompleto_impede_a_remocao()
    {
        Action<Fake>[] problems =
        [
            f => f.ExportCode = 5,
            f => f.Damage = d => File.Delete(Path.Combine(d, "nvhda.inf")),
            f => f.Damage = d => File.Delete(Path.Combine(d, "sub", "nvhda64v.sys")),
            f => f.Damage = d => File.WriteAllText(Path.Combine(d, "sub", "nvhda64v.sys"), "")
        ];
        foreach (var problem in problems)
        {
            using var tmp = new TestSetup.TempFolder();
            var f = new Fake(tmp);
            problem(f);
            Assert.False((await f.Remove()).Ok);
            Assert.Equal(["/export-driver"], f.Commands);
            Assert.False(Directory.Exists(f.Session.Folder));
            Assert.True(File.Exists(Path.Combine(f.Package.StoreFolder, "nvhda.inf")));
        }
    }

    [Fact]
    public async Task Recusa_do_windows_descarta_a_copia_e_nao_registra()
    {
        using var tmp = new TestSetup.TempFolder();
        var f = new Fake(tmp) { DeleteCode = 5 };
        var r = await f.Remove();
        Assert.False(r.Ok);
        Assert.Contains("5", r.Message);
        Assert.Empty(f.Session.Manifest.Items);
        Assert.False(Directory.Exists(f.Session.Folder));
    }

    [Fact]
    public async Task Nome_invalido_nao_executa_nada()
    {
        using var tmp = new TestSetup.TempFolder();
        var r = await DriverStoreService.RemoveAsync(Old with { PublishedName = "*" }, new BackupSession(tmp.Path, "x"), _ => throw new InvalidOperationException());
        Assert.False(r.Ok);
    }
}

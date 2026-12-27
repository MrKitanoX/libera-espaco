using System.Text;
using LiberaEspaco.Native;
using LiberaEspaco.Services;
using Xunit;

namespace LiberaEspaco.Tests;

public class RepairTests
{
    private static readonly Encoding Oem = CodePagesEncodingProvider.Instance.GetEncoding(850)!;
    private static readonly Encoding Ansi = CodePagesEncodingProvider.Instance.GetEncoding(1252)!;

    // ---------------- comandos

    [Theory]
    [InlineData(RepairToolId.SystemFiles, "dism.exe /Online /Cleanup-Image /RestoreHealth /NoRestart|sfc.exe /scannow")]
    [InlineData(RepairToolId.CheckDisk, "chkdsk.exe D: /scan")]
    [InlineData(RepairToolId.Optimize, "defrag.exe D: /O /U")]
    [InlineData(RepairToolId.FlushDns, "ipconfig.exe /flushdns")]
    [InlineData(RepairToolId.ResetNetwork, "ipconfig.exe /all|netsh.exe winsock reset|netsh.exe int ip reset")]
    [InlineData(RepairToolId.PrintQueue, "sc.exe query spooler|net.exe stop spooler /y|net.exe start spooler")]
    [InlineData(RepairToolId.RestartExplorer, "")]
    public void Comandos_montados(RepairToolId id, string expected)
        => Assert.Equal(expected, string.Join("|", RepairService.Commands(id, "d:")));

    [Theory]
    [InlineData("")]
    [InlineData("C")]
    [InlineData("C:\\")]
    [InlineData("C: /f")]
    [InlineData("C:\n")]
    public void Unidade_invalida_e_recusada(string drive)
        => Assert.Throws<ArgumentException>(() => RepairService.Commands(RepairToolId.CheckDisk, drive));

    [Fact]
    public void Executaveis_vem_do_System32()
        => Assert.All(Enum.GetValues<RepairToolId>().SelectMany(id => RepairService.Commands(id, "C:", "x")),
            c => Assert.Equal(Environment.SystemDirectory, Path.GetDirectoryName(c.FullPath)));

    [Fact]
    public void Tudo_que_altera_o_PC_tem_confirmacao()
    {
        Assert.All(RepairService.Tools().Where(t => t.Id != RepairToolId.BatteryReport), t => Assert.NotEmpty(t.Confirm));
        Assert.Equal(Enum.GetValues<RepairToolId>().Length, RepairService.Tools().Select(t => t.Id).Distinct().Count());
    }

    [Fact]
    public void Catalogo_todo_traduzido()
    {
        var en = L.LoadEnglishDictionary();
        Assert.All(RepairService.Tools().SelectMany(t => new[] { t.Group, t.Name, t.Description, t.ActionText, t.Time, t.Confirm }).Where(s => s.Length > 0),
            s => Assert.True(en.ContainsKey(s), "sem tradução: " + s));
    }

    // ---------------- decodificação

    private static string Decode(byte[] data, int chunk)
    {
        var d = new RepairOutputDecoder(Oem, Ansi);
        var sb = new StringBuilder();
        for (var i = 0; i < data.Length; i += chunk) sb.Append(d.Push(data.AsSpan(i, Math.Min(chunk, data.Length - i))));
        return sb.Append(d.Flush()).ToString();
    }

    [Theory]
    [InlineData(1)]
    [InlineData(3)]
    [InlineData(4096)]
    public void Decodifica_cada_ferramenta_mesmo_em_pedacos(int chunk)
    {
        const string sfc = "\r\r\nVocê precisa ser um administrador\r\r\n", dism = "Permissões elevadas são obrigatórias para execução\r\n",
            chkdsk = "Verifica um disco e exibe um relatório de status.\r\n", netsh = "Comentários: retorna o Catálogo Winsock ao estado inicial.\r\n";
        Assert.Equal(sfc, Decode(Encoding.Unicode.GetBytes(sfc), chunk));
        Assert.Equal(dism, Decode(Oem.GetBytes(dism), chunk));
        Assert.Equal(chkdsk, Decode(Ansi.GetBytes(chkdsk), chunk));
        Assert.Equal(netsh, Decode(Encoding.UTF8.GetBytes(netsh), chunk));
        Assert.Equal("sem quebra no fim", Decode(Encoding.ASCII.GetBytes("sem quebra no fim"), chunk));
        Assert.Equal("á", Decode(Encoding.Unicode.GetPreamble().Concat(Encoding.Unicode.GetBytes("á")).ToArray(), chunk));
    }

    // ---------------- linhas e progresso

    [Fact]
    public void CR_reescreve_a_linha_e_CRCRLF_nao_apaga()
    {
        var b = new RepairOutputBuffer();
        b.Append("Iniciando\r\r\nVerificação 3% concluída.\rVerificação 4% concluída.\r");
        Assert.Equal(4, b.Percent);
        b.Append("Verificação 100% concluída.\r\r\nFim\r\n");
        Assert.Equal(["Iniciando", "Verificação 100% concluída.", "Fim"], b.Text().Split(Environment.NewLine));
        Assert.Equal(100, b.Percent);
    }

    [Fact]
    public void Barra_do_DISM_em_varias_linhas_vira_uma()
    {
        var b = new RepairOutputBuffer();
        b.Append("Versão: 10.0\r\n\r\n[==      3.8%      ]\r\n\r[=====  45.0%     ]\r\n[====100.0%====]\r\nOK\r\n");
        Assert.Equal(["Versão: 10.0", "", "[====100.0%====]", "OK"], b.Text().Split(Environment.NewLine));
    }

    [Theory]
    [InlineData("Progress: 10 of 200 done; Stage: 50%; Total:  7%; ETA:   0:00:12", 7)]
    [InlineData("[===   45.0%   ]", 45)]
    [InlineData("12,5 % concluído", 12.5)]
    [InlineData("250%", -1)]
    [InlineData("sem número", -1)]
    public void Porcentagem(string line, double expected) => Assert.Equal(expected, RepairOutputBuffer.ParsePercent(line));

    // ---------------- resultados

    private static readonly DateTime Start = new(2026, 12, 27, 10, 0, 0);
    private static string Sr(string time, string text) => "2026-12-27 " + time + ", Info                  CSI    00000abc [SR] " + text;

    [Fact]
    public void Log_do_sfc_ignora_execucoes_antigas()
    {
        var old = Sr("09:00:00", "Cannot repair member file [l:12]'x.dll' of Y");
        Assert.Equal(new SfcLogSummary(true, false, false),
            SfcLogSummary.Parse([old, "lixo", Sr("10:00:05", "Verifying 100 components"), Sr("10:01:00", "Verify complete"), Sr("10:02:00", "Repairing 0 components"), Sr("10:02:01", "Repair complete")], Start));
        Assert.Equal(new SfcLogSummary(true, true, false), SfcLogSummary.Parse([Sr("10:01:00", "Verify complete"), Sr("10:02:00", "Repairing 2 components")], Start));
        Assert.Equal(new SfcLogSummary(true, false, true), SfcLogSummary.Parse([Sr("10:01:00", "Verify complete"), Sr("10:02:00", "Cannot repair member file [l:12]'x.dll' of Y")], Start));
        Assert.False(SfcLogSummary.Parse([old], Start).Verified);
    }

    [Fact]
    public void Resultado_do_sfc_so_e_bom_com_confirmacao_no_log()
    {
        Assert.Equal(RepairOutcome.Ok, RepairService.InterpretSfc(0, new(true, false, false)).Outcome);
        Assert.True(RepairService.InterpretSfc(0, new(true, true, false)).NeedsRestart);
        Assert.Equal(RepairOutcome.Warning, RepairService.InterpretSfc(0, new(true, true, true)).Outcome);
        Assert.Equal(RepairOutcome.Warning, RepairService.InterpretSfc(0, null).Outcome);
        Assert.Equal(RepairOutcome.Failed, RepairService.InterpretSfc(1, new(false, false, false)).Outcome);
        Assert.Equal(RepairOutcome.Warning, RepairService.InterpretSfc(1, new(true, false, false)).Outcome);
    }

    [Fact]
    public void Codigos_de_saida()
    {
        Assert.Equal(RepairOutcome.Ok, RepairService.InterpretDism(0).Outcome);
        Assert.True(RepairService.InterpretDism(3010).NeedsRestart);
        Assert.Contains("internet", RepairService.InterpretDism(unchecked((int)0x800F081F)).Message);
        Assert.Contains("0x800F0922", RepairService.InterpretDism(unchecked((int)0x800F0922)).Message);
        Assert.Equal([RepairOutcome.Ok, RepairOutcome.Ok, RepairOutcome.Ok, RepairOutcome.Warning, RepairOutcome.Failed],
            new[] { 0, 1, 2, 3, 50 }.Select(c => RepairService.InterpretChkdsk(c, "C:").Outcome));
        Assert.Equal((RepairOutcome.Ok, true), (RepairService.InterpretNetwork(0, 0).Outcome, RepairService.InterpretNetwork(0, 0).NeedsRestart));
        Assert.Equal((RepairOutcome.Warning, true), (RepairService.InterpretNetwork(0, 1).Outcome, RepairService.InterpretNetwork(0, 1).NeedsRestart));
        Assert.Equal((RepairOutcome.Failed, false), (RepairService.InterpretNetwork(1, 1).Outcome, RepairService.InterpretNetwork(1, 1).NeedsRestart));
    }

    [Theory]
    [InlineData("    TIPO                       : 110  WIN32_OWN_PROCESS  (interactive)\r\n    ESTADO                     : 4  RUNNING \r\n", 4)]
    [InlineData("        TYPE               : 110  WIN32_OWN_PROCESS  (interactive)\r\n        STATE              : 1  STOPPED \r\n        WIN32_EXIT_CODE    : 0  (0x0)", 1)]
    [InlineData("[SC] EnumQueryServicesStatus:OpenService FAILED 1060:", 0)]
    public void Estado_do_servico(string output, int expected) => Assert.Equal(expected, RepairService.ServiceState(output));

    // ---------------- sequência, com comandos de mentira

    private sealed class Fake
    {
        public readonly TestSetup.TempFolder Dir = new();
        public readonly List<string> Ran = [];
        public Func<RepairCommand, RepairSession, int> Reply = (_, _) => 0;
        public ShellRestartResult Shell = ShellRestartResult.Ok;
        public bool SameUser = true;

        public Task<RepairResult> Run(RepairToolId id, CancellationToken ct = default)
        {
            var service = new RepairService
            {
                Execute = (c, s, _, _) => { Ran.Add(c.ToString()); return Task.FromResult(Reply(c, s)); },
                RestartShell = a => { Ran.Add("explorer"); a?.Invoke(); return Shell; },
                ShellIsCurrentUser = () => SameUser,
                CbsLog = Path.Combine(Dir.Path, "CBS.log"), SpoolFolder = Path.Combine(Dir.Path, "PRINTERS"),
                LocalAppData = Path.Combine(Dir.Path, "Local"), OutputFolder = Path.Combine(Dir.Path, "out"), LogRetryDelay = TimeSpan.Zero
            };
            return service.RunAsync(RepairService.Tools().First(t => t.Id == id), "C:", new RepairSession(), ct);
        }
    }

    // a trava de "uma por vez" é do processo todo, então a sequência inteira fica num teste só
    [Fact]
    public async Task Sequencias_com_comandos_de_mentira()
    {
        // DISM e depois SFC, com o resultado lido do log
        var f = new Fake();
        f.Reply = (c, s) =>
        {
            if (c.Exe == "sfc.exe")
                f.Dir.Write("CBS.log", DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss") + ", Info   CSI  0001 [SR] Verify complete\r\n");
            return 0;
        };
        var r = await f.Run(RepairToolId.SystemFiles);
        Assert.Equal(RepairOutcome.Ok, r.Outcome);
        Assert.Equal(2, f.Ran.Count);
        Assert.Contains("> sfc.exe /scannow", File.ReadAllText(r.LogFile));

        // DISM falhou: o SFC roda mesmo assim, mas o resultado não é "ok"
        f = new Fake { Reply = (c, _) => c.Exe == "dism.exe" ? unchecked((int)0x800F081F) : 0 };
        Assert.Equal(RepairOutcome.Failed, (await f.Run(RepairToolId.SystemFiles)).Outcome);
        Assert.Equal(2, f.Ran.Count);

        // parar durante o DISM: ele termina e o SFC não começa
        using var cts = new CancellationTokenSource();
        f = new Fake { Reply = (_, s) => { Assert.Equal(RepairCancelMode.AfterStep, s.CancelMode); cts.Cancel(); return 0; } };
        Assert.Equal(RepairOutcome.Cancelled, (await f.Run(RepairToolId.SystemFiles, cts.Token)).Outcome);
        Assert.Single(f.Ran);

        // fila de impressão: só .spl e .shd
        f = new Fake { Reply = (c, s) => { if (c.Exe == "sc.exe") s.Output.Append(" STATE : 4  RUNNING \r\n"); return 0; } };
        f.Dir.Write("PRINTERS/00001.SPL", "x"); f.Dir.Write("PRINTERS/00001.SHD", "x"); f.Dir.Write("PRINTERS/outro.txt", "x");
        Assert.Equal(RepairOutcome.Ok, (await f.Run(RepairToolId.PrintQueue)).Outcome);
        Assert.Equal(["outro.txt"], Directory.GetFiles(Path.Combine(f.Dir.Path, "PRINTERS")).Select(Path.GetFileName));
        Assert.Equal("net.exe start spooler", f.Ran[^1]);

        // serviço de impressão já parado: continua parado
        f = new Fake { Reply = (c, s) => { if (c.Exe == "sc.exe") s.Output.Append(" STATE : 1  STOPPED \r\n"); return 0; } };
        await f.Run(RepairToolId.PrintQueue);
        Assert.Equal(["sc.exe query spooler"], f.Ran);

        // não parou: não apaga nada
        f = new Fake { Reply = (c, _) => c.Args[0] == "stop" ? 5 : 0 };
        var spl = f.Dir.Write("PRINTERS/1.spl", "x");
        Assert.Equal(RepairOutcome.Failed, (await f.Run(RepairToolId.PrintQueue)).Outcome);
        Assert.True(File.Exists(spl));

        // ícones: só os arquivos do cache
        f = new Fake();
        f.Dir.Write("Local/IconCache.db", "x"); f.Dir.Write("Local/Microsoft/Windows/Explorer/iconcache_16.db", "x");
        f.Dir.Write("Local/Microsoft/Windows/Explorer/thumbcache_96.db", "x");
        var keep = f.Dir.Write("Local/Microsoft/Windows/Explorer/RecommendationsFilterList.json", "x");
        Assert.Equal(RepairOutcome.Ok, (await f.Run(RepairToolId.IconCache)).Outcome);
        Assert.Equal([keep.Replace('/', '\\')], Directory.GetFiles(Path.Combine(f.Dir.Path, "Local"), "*", SearchOption.AllDirectories));

        // outra conta: o Explorador nem é tocado
        f = new Fake { SameUser = false };
        Assert.Equal(RepairOutcome.Failed, (await f.Run(RepairToolId.IconCache)).Outcome);
        Assert.Empty(f.Ran);

        // Explorador elevado ou ausente não é sucesso
        Assert.Equal(RepairOutcome.Warning, (await new Fake { Shell = ShellRestartResult.Elevated }.Run(RepairToolId.RestartExplorer)).Outcome);
        Assert.Equal(RepairOutcome.Failed, (await new Fake { Shell = ShellRestartResult.Missing }.Run(RepairToolId.RestartExplorer)).Outcome);

        // uma por vez
        Task<RepairResult>? second = null;
        f = new Fake { Reply = (_, _) => { second = new Fake().Run(RepairToolId.FlushDns); return 0; } };
        Assert.Equal(RepairOutcome.Ok, (await f.Run(RepairToolId.FlushDns)).Outcome);
        Assert.Equal(RepairOutcome.Failed, (await second!).Outcome);

        // exceção vira resultado e libera a trava
        f = new Fake { Reply = (_, _) => throw new System.ComponentModel.Win32Exception(740) };
        Assert.Contains("administrador", (await f.Run(RepairToolId.FlushDns)).Message);
        Assert.Equal(RepairOutcome.Ok, (await new Fake().Run(RepairToolId.FlushDns)).Outcome);
    }
}

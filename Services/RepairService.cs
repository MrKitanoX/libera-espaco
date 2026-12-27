using System.ComponentModel;
using System.Diagnostics;
using System.Net.NetworkInformation;
using System.Runtime.InteropServices;
using System.Text.RegularExpressions;
using LiberaEspaco.Native;
using Microsoft.Win32;

namespace LiberaEspaco.Services;

public enum RepairToolId { SystemFiles, StoreCache, BatteryReport, CheckDisk, Optimize, FlushDns, ResetNetwork, IconCache, RestartExplorer, PrintQueue }
public enum RepairOutcome { Ok, Warning, Failed, Cancelled }
/// <summary>AfterStep: a etapa atual termina antes de parar.</summary>
public enum RepairCancelMode { None, AfterStep, Now }

/// <summary>Um comando do Windows: executável em System32 e argumentos separados.</summary>
public sealed record RepairCommand(string Exe, params string[] Args)
{
    public string FullPath => Path.Combine(Environment.SystemDirectory, Exe);
    public override string ToString() => Exe + " " + string.Join(" ", Args.Select(a => a.Contains(' ') ? "\"" + a + "\"" : a));
}

public sealed record RepairResult(RepairOutcome Outcome, string Message, bool NeedsRestart = false)
{
    /// <summary>Saída completa salva em arquivo.</summary>
    public string LogFile { get; init; } = "";
    /// <summary>Arquivo gerado para o usuário abrir (relatório de bateria).</summary>
    public string OpenFile { get; init; } = "";
}

/// <summary>Andamento de uma execução, lido pela interface enquanto o trabalho roda em outra thread.</summary>
public sealed class RepairSession
{
    public RepairOutputBuffer Output { get; } = new();
    public volatile string Phase = "";
    public volatile RepairCancelMode CancelMode = RepairCancelMode.None;

    public void Step(string phase, RepairCancelMode cancel)
    {
        Phase = phase;
        CancelMode = cancel;
        Output.ResetPercent();
    }
}

public sealed class RepairTool
{
    public required RepairToolId Id { get; init; }
    public required string Group { get; init; }
    public required string Name { get; init; }
    public required string Description { get; init; }
    public required string Glyph { get; init; }
    public required string ActionText { get; init; }
    public required string Time { get; init; }
    /// <summary>Consequências, mostradas na confirmação. Vazio: não altera nada, então não pergunta.</summary>
    public string Confirm { get; init; } = "";
    public bool RequiresAdmin { get; init; } = true;
    public bool NeedsRestart { get; init; }
    public bool PerDrive { get; init; }
}

/// <summary>Ferramentas oficiais de reparo do Windows. Uma por vez.</summary>
public sealed partial class RepairService
{
    private static int _running;

    // trocados nos testes
    internal Func<RepairCommand, RepairSession, bool, CancellationToken, Task<int>> Execute { get; init; } = RunProcessAsync;
    internal Func<Action?, ShellRestartResult> RestartShell { get; init; } = ShellProcess.Restart;
    internal Func<bool> ShellIsCurrentUser { get; init; } = ShellProcess.IsCurrentUser;
    internal string CbsLog { get; init; } = Path.Combine(WindowsDir, "Logs", "CBS", "CBS.log");
    internal string SpoolFolder { get; init; } = DefaultSpoolFolder();
    internal string LocalAppData { get; init; } = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
    internal string OutputFolder { get; init; } = Path.Combine(Log.LogDirectory, "reparo");
    internal TimeSpan LogRetryDelay { get; init; } = TimeSpan.FromSeconds(2);

    private static string WindowsDir => Environment.GetFolderPath(Environment.SpecialFolder.Windows);
    private static string DismLog => Path.Combine(WindowsDir, "Logs", "DISM", "dism.log");

    // ------------------------------------------------------------------------------------------------ catálogo

    public static IReadOnlyList<RepairTool> Tools()
    {
        string system = L.T("Sistema"), disks = L.T("Discos"), network = L.T("Rede"), desktop = L.T("Área de trabalho e impressão");
        return
        [
            new() { Id = RepairToolId.SystemFiles, Group = system, Glyph = "\uE90F", ActionText = L.T("Verificar e reparar"), Time = L.T("10 a 40 min"),
                Name = L.T("Arquivos do Windows"), Description = L.T("Procura arquivos do sistema danificados e troca por cópias originais."),
                Confirm = L.T("Roda o DISM e depois o SFC. O DISM pode baixar arquivos do Windows Update. O PC fica mais lento, mas pode ser usado. Uma etapa iniciada vai até o fim, para não deixar o sistema pela metade.") },
            new() { Id = RepairToolId.StoreCache, Group = system, Glyph = "\uE719", ActionText = L.T("Limpar"), Time = L.T("menos de 1 min"),
                Name = L.T("Cache da Microsoft Store"), Description = L.T("Ajuda quando a loja não abre ou não baixa. Seus aplicativos ficam."),
                Confirm = L.T("Apaga o cache da loja. A Microsoft Store abre sozinha no fim.") },
            new() { Id = RepairToolId.BatteryReport, Group = system, Glyph = "\uE83F", ActionText = L.T("Gerar relatório"), Time = L.T("segundos"), RequiresAdmin = false,
                Name = L.T("Relatório de bateria"), Description = L.T("Mostra o desgaste e o histórico de uso da bateria.") },

            new() { Id = RepairToolId.CheckDisk, Group = disks, Glyph = "\uE9D9", ActionText = L.T("Verificar"), Time = L.T("1 a 30 min"), PerDrive = true,
                Name = L.T("Verificar disco"), Description = L.T("Procura erros no sistema de arquivos com o Windows em uso."),
                Confirm = L.T("O Windows verifica a unidade {0} sem desligar nada e corrige o que for possível em uso. Pode ser cancelado.") },
            new() { Id = RepairToolId.Optimize, Group = disks, Glyph = "\uE945", ActionText = L.T("Otimizar"), Time = L.T("minutos em SSD, horas em HD"), PerDrive = true,
                Name = L.T("Otimizar unidade"), Description = L.T("Faz TRIM em SSD e desfragmenta HD. O Windows já faz isso toda semana."),
                Confirm = L.T("O Windows escolhe o método certo para a unidade {0}. Pode ser cancelado.") },

            new() { Id = RepairToolId.FlushDns, Group = network, Glyph = "\uE774", ActionText = L.T("Limpar"), Time = L.T("segundos"), RequiresAdmin = false,
                Name = L.T("Cache DNS"), Description = L.T("Ajuda quando um site mudou de endereço e não abre só neste PC."),
                Confirm = L.T("Apaga os endereços de sites guardados. O Windows busca de novo quando precisar.") },
            new() { Id = RepairToolId.ResetNetwork, Group = network, Glyph = "\uE839", ActionText = L.T("Redefinir"), Time = L.T("menos de 1 min"), NeedsRestart = true,
                Name = L.T("Redefinir rede"), Description = L.T("Volta o Winsock e o TCP/IP ao padrão. Use se a conexão não funciona."),
                Confirm = L.T("Apaga IP e DNS configurados à mão, e programas de VPN podem precisar ser configurados de novo. As configurações atuais são salvas no log antes. Só vale depois de reiniciar o PC.") },

            new() { Id = RepairToolId.IconCache, Group = desktop, Glyph = "\uE8B9", ActionText = L.T("Reconstruir"), Time = L.T("menos de 1 min"), RequiresAdmin = false,
                Name = L.T("Ícones e miniaturas"), Description = L.T("Corrige ícones em branco ou trocados."),
                Confirm = L.T("O Explorador reinicia: a barra de tarefas some por alguns segundos, as pastas abertas fecham e cópias de arquivos em andamento são interrompidas.") },
            new() { Id = RepairToolId.RestartExplorer, Group = desktop, Glyph = "\uE72C", ActionText = L.T("Reiniciar"), Time = L.T("segundos"), RequiresAdmin = false,
                Name = L.T("Explorador de Arquivos"), Description = L.T("Destrava a barra de tarefas, o menu Iniciar e as pastas."),
                Confirm = L.T("A barra de tarefas some por alguns segundos, as pastas abertas fecham e cópias de arquivos em andamento são interrompidas.") },
            new() { Id = RepairToolId.PrintQueue, Group = desktop, Glyph = "\uE749", ActionText = L.T("Limpar"), Time = L.T("menos de 1 min"),
                Name = L.T("Fila de impressão"), Description = L.T("Remove documentos presos na fila. As impressoras ficam."),
                Confirm = L.T("Cancela todos os documentos na fila, de todas as impressoras e usuários.") }
        ];
    }

    /// <summary>Comandos que a ferramenta roda, na ordem.</summary>
    public static IReadOnlyList<RepairCommand> Commands(RepairToolId id, string drive = "", string reportFile = "") => id switch
    {
        RepairToolId.SystemFiles => [new("dism.exe", "/Online", "/Cleanup-Image", "/RestoreHealth", "/NoRestart"), new("sfc.exe", "/scannow")],
        RepairToolId.StoreCache => [new("wsreset.exe")],
        RepairToolId.BatteryReport => [new("powercfg.exe", "/batteryreport", "/output", reportFile)],
        RepairToolId.CheckDisk => [new("chkdsk.exe", ValidDrive(drive), "/scan")],
        RepairToolId.Optimize => [new("defrag.exe", ValidDrive(drive), "/O", "/U")],
        RepairToolId.FlushDns => [new("ipconfig.exe", "/flushdns")],
        RepairToolId.ResetNetwork => [new("ipconfig.exe", "/all"), new("netsh.exe", "winsock", "reset"), new("netsh.exe", "int", "ip", "reset")],
        RepairToolId.PrintQueue => [new("sc.exe", "query", "spooler"), new("net.exe", "stop", "spooler", "/y"), new("net.exe", "start", "spooler")],
        _ => []
    };

    internal static string ValidDrive(string drive)
        => DriveRegex().IsMatch(drive) ? drive.ToUpperInvariant() : throw new ArgumentException("Unidade inválida: " + drive);

    /// <summary>Unidades fixas que a ferramenta aceita ("C:"). chkdsk /scan só existe em NTFS.</summary>
    public static List<string> DrivesFor(RepairToolId id)
    {
        var result = new List<string>();
        foreach (var d in DriveInfo.GetDrives())
        {
            try
            {
                if (d.DriveType != DriveType.Fixed || !d.IsReady) continue;
                if (d.DriveFormat == "NTFS" || (id == RepairToolId.Optimize && d.DriveFormat == "ReFS")) result.Add(d.Name[..2]);
            }
            catch (Exception ex) { Log.Warn("Unidade " + d.Name + ": " + ex.Message); }
        }
        return result;
    }

    public static bool HasBattery()
        => GetSystemPowerStatus(out var s) && s.BatteryFlag != 255 && (s.BatteryFlag & 128) == 0;

    /// <summary>Conexões ativas com IPv4 definido à mão: a redefinição da rede apaga essa configuração.</summary>
    public static List<string> StaticIpAdapters()
    {
        var names = new List<string>();
        try
        {
            foreach (var n in NetworkInterface.GetAllNetworkInterfaces())
            {
                if (n.OperationalStatus != OperationalStatus.Up || n.NetworkInterfaceType is NetworkInterfaceType.Loopback or NetworkInterfaceType.Tunnel) continue;
                var ip = n.GetIPProperties();
                if (ip.GatewayAddresses.Count == 0) continue;
                try { if (!ip.GetIPv4Properties().IsDhcpEnabled) names.Add(n.Name); } catch (NetworkInformationException) { /* sem IPv4 */ }
            }
        }
        catch (Exception ex) { Log.Warn("Não foi possível ler as conexões de rede: " + ex.Message); }
        return names;
    }

    // ------------------------------------------------------------------------------------------------ execução

    /// <summary>Roda a ferramenta. Nunca lança: erro e cancelamento viram resultado.</summary>
    public async Task<RepairResult> RunAsync(RepairTool tool, string drive, RepairSession session, CancellationToken ct)
    {
        if (Interlocked.CompareExchange(ref _running, 1, 0) != 0)
            return new(RepairOutcome.Failed, L.T("Outro reparo está em andamento. Espere ele terminar."));
        try
        {
            Log.Info("Reparo iniciado: " + tool.Id + (tool.PerDrive ? " " + drive : ""));
            RepairResult result;
            try
            {
                result = await (tool.Id switch
                {
                    RepairToolId.SystemFiles => SystemFilesAsync(session, ct),
                    RepairToolId.StoreCache => StoreCacheAsync(session, ct),
                    RepairToolId.BatteryReport => BatteryReportAsync(session, ct),
                    RepairToolId.CheckDisk => CheckDiskAsync(drive, session, ct),
                    RepairToolId.Optimize => OptimizeAsync(drive, session, ct),
                    RepairToolId.FlushDns => FlushDnsAsync(session, ct),
                    RepairToolId.ResetNetwork => ResetNetworkAsync(session),
                    RepairToolId.IconCache => IconCacheAsync(session),
                    RepairToolId.RestartExplorer => RestartExplorerAsync(session),
                    _ => PrintQueueAsync(session)
                });
            }
            catch (OperationCanceledException) { result = new(RepairOutcome.Cancelled, L.T("Cancelado.")); }
            catch (Win32Exception ex) when (ex.NativeErrorCode == 740) { result = new(RepairOutcome.Failed, NeedsAdminText); }
            catch (Exception ex)
            {
                Log.Error("Falha no reparo " + tool.Id, ex);
                result = new(RepairOutcome.Failed, L.T("Erro: ") + ex.Message);
            }
            session.CancelMode = RepairCancelMode.None;
            Log.Info("Reparo " + tool.Id + ": " + result.Outcome + ". " + result.Message);
            return result with { LogFile = SaveOutput(tool.Id, session, result) };
        }
        finally { Interlocked.Exchange(ref _running, 0); }
    }

    private static string NeedsAdminText => L.T("Esta ferramenta precisa do LiberaEspaço aberto como administrador.");

    private async Task<int> StepAsync(RepairCommand cmd, RepairSession session, bool cancellable, CancellationToken ct)
    {
        session.Output.AppendLine("> " + cmd);
        var code = await Execute(cmd, session, cancellable, ct).ConfigureAwait(false);
        session.Output.AppendLine("[" + CodeText(code) + "]");
        Log.Info(cmd + " terminou com " + CodeText(code));
        return code;
    }

    private async Task<RepairResult> SystemFilesAsync(RepairSession session, CancellationToken ct)
    {
        var cmds = Commands(RepairToolId.SystemFiles);
        session.Step(L.T("Etapa 1 de 2: DISM confere as cópias originais do Windows"), RepairCancelMode.AfterStep);
        var dism = await StepAsync(cmds[0], session, false, CancellationToken.None);
        if (dism == 740) return new(RepairOutcome.Failed, NeedsAdminText);
        if (ct.IsCancellationRequested)
        {
            var d = InterpretDism(dism);
            return d with { Outcome = RepairOutcome.Cancelled, Message = L.T("O SFC não rodou, como você pediu.") + " " + d.Message };
        }

        session.Step(L.T("Etapa 2 de 2: SFC verifica os arquivos em uso"), RepairCancelMode.None);
        var since = DateTime.Now;
        long offset = 0;
        try { offset = new FileInfo(CbsLog).Length; } catch { /* sem log ainda */ }
        var sfc = await StepAsync(cmds[1], session, false, CancellationToken.None);
        session.Phase = L.T("Lendo o resultado do SFC…");
        SfcLogSummary? log = null;
        // o Windows grava o CBS.log com alguns segundos de atraso
        for (var i = 0; i < 4; i++)
        {
            try { log = await Task.Run(() => SfcLogSummary.Read(CbsLog, offset, since)); }
            catch (Exception ex) { Log.Warn("CBS.log: " + ex.Message); }
            if (log?.Verified == true) break;
            await Task.Delay(LogRetryDelay, CancellationToken.None);
        }
        return Combine(InterpretDism(dism), InterpretSfc(sfc, log));
    }

    internal static RepairResult InterpretDism(int code) => unchecked((uint)code) switch
    {
        0 => new(RepairOutcome.Ok, L.T("As cópias originais do Windows estão íntegras.")),
        3010 => new(RepairOutcome.Ok, L.T("O DISM terminou e pede para reiniciar o PC."), true),
        740 => new(RepairOutcome.Failed, NeedsAdminText),
        0x800F081F or 0x800F0906 or 0x800F0907 or 0x800F0954 => new(RepairOutcome.Failed,
            L.T("O DISM não conseguiu obter os arquivos originais. Confira a internet e o Windows Update e tente de novo.")),
        0x800F0806 => new(RepairOutcome.Failed, L.T("Há uma atualização do Windows pendente. Reinicie o PC e tente de novo."), true),
        112 or 0x80070070 => new(RepairOutcome.Failed, L.T("Falta espaço livre na unidade do Windows para o DISM trabalhar.")),
        _ => new(RepairOutcome.Failed, L.F("O DISM não concluiu (código {0}). Detalhes em {1}.", CodeText(code), DismLog))
    };

    internal static RepairResult InterpretSfc(int code, SfcLogSummary? log)
    {
        // o código de saída do sfc não é documentado: quem decide é o log
        var cbs = Path.Combine(WindowsDir, "Logs", "CBS", "CBS.log");
        if (log is not { Verified: true })
            return code == 0
                ? new(RepairOutcome.Warning, L.F("O SFC terminou, mas não foi possível confirmar o resultado. Veja a saída ou {0}.", cbs))
                : new(RepairOutcome.Failed, L.F("O SFC não concluiu (código {0}). Reinicie o PC e tente de novo. Detalhes em {1}.", CodeText(code), cbs));
        if (log.CannotRepair)
            return new(RepairOutcome.Warning, L.F("O SFC encontrou arquivos que não conseguiu reparar. Reinicie o PC e rode de novo. A lista está em {0}.", cbs));
        if (log.Repaired) return new(RepairOutcome.Ok, L.T("O SFC encontrou arquivos danificados e reparou. Reinicie o PC para concluir."), true);
        return code == 0
            ? new(RepairOutcome.Ok, L.T("O SFC não encontrou arquivos danificados."))
            : new(RepairOutcome.Warning, L.F("O SFC terminou com o código {0}. Detalhes em {1}.", CodeText(code), cbs));
    }

    private static RepairResult Combine(RepairResult a, RepairResult b)
        => new((RepairOutcome)Math.Max((int)a.Outcome, (int)b.Outcome), a.Message + " " + b.Message, a.NeedsRestart || b.NeedsRestart);

    private async Task<RepairResult> CheckDiskAsync(string drive, RepairSession session, CancellationToken ct)
    {
        session.Step(L.F("Verificando a unidade {0}", drive), RepairCancelMode.Now);
        return InterpretChkdsk(await StepAsync(Commands(RepairToolId.CheckDisk, drive)[0], session, true, ct), drive);
    }

    /// <summary>Códigos documentados do chkdsk: 0 sem erros, 1 corrigidos, 2 limpeza não feita, 3 não verificou ou não corrigiu.</summary>
    internal static RepairResult InterpretChkdsk(int code, string drive) => code switch
    {
        0 => new(RepairOutcome.Ok, L.F("Nenhum erro na unidade {0}.", drive)),
        1 => new(RepairOutcome.Ok, L.F("Erros encontrados e corrigidos na unidade {0}.", drive)),
        2 => new(RepairOutcome.Ok, L.F("Nenhum erro grave na unidade {0}. Veja a saída.", drive)),
        3 => new(RepairOutcome.Warning, L.F("A unidade {0} não pôde ser verificada ou tem erros que só saem com ela fora de uso. Veja a saída. Para corrigir, faça backup e rode chkdsk {0} /spotfix como administrador.", drive)),
        _ => new(RepairOutcome.Failed, L.F("A verificação não concluiu (código {0}). Veja a saída.", CodeText(code)))
    };

    private async Task<RepairResult> OptimizeAsync(string drive, RepairSession session, CancellationToken ct)
    {
        session.Step(L.F("Otimizando a unidade {0}", drive), RepairCancelMode.Now);
        var code = await StepAsync(Commands(RepairToolId.Optimize, drive)[0], session, true, ct);
        return code == 0
            ? new(RepairOutcome.Ok, L.F("Unidade {0} otimizada.", drive))
            : new(RepairOutcome.Failed, L.F("O Windows não otimizou a unidade {0} (código {1}). O motivo está na saída.", drive, CodeText(code)));
    }

    private async Task<RepairResult> FlushDnsAsync(RepairSession session, CancellationToken ct)
    {
        session.Step(L.T("Limpando o cache DNS"), RepairCancelMode.Now);
        var code = await StepAsync(Commands(RepairToolId.FlushDns)[0], session, true, ct);
        return code == 0
            ? new(RepairOutcome.Ok, L.T("Cache DNS limpo."))
            : new(RepairOutcome.Failed, L.F("O Windows não limpou o cache DNS (código {0}). O serviço Cliente DNS pode estar parado.", CodeText(code)));
    }

    private async Task<RepairResult> ResetNetworkAsync(RepairSession session)
    {
        var cmds = Commands(RepairToolId.ResetNetwork);
        session.Step(L.T("Guardando as configurações atuais"), RepairCancelMode.None);
        await StepAsync(cmds[0], session, false, CancellationToken.None);
        session.Phase = L.T("Redefinindo Winsock e TCP/IP");
        var winsock = await StepAsync(cmds[1], session, false, CancellationToken.None);
        var ip = await StepAsync(cmds[2], session, false, CancellationToken.None);
        return InterpretNetwork(winsock, ip);
    }

    internal static RepairResult InterpretNetwork(int winsock, int ip) => (winsock == 0, ip == 0) switch
    {
        (true, true) => new(RepairOutcome.Ok, L.T("Rede redefinida. Reinicie o PC para valer."), true),
        // o netsh devolve erro se uma única chave protegida recusar acesso, mesmo com o resto redefinido
        (true, false) => new(RepairOutcome.Warning, L.T("Winsock redefinido. O TCP/IP relatou erro em pelo menos um item, o que é comum. Reinicie o PC e teste a conexão."), true),
        (false, true) => new(RepairOutcome.Warning, L.T("TCP/IP redefinido, mas o Winsock não. Reinicie o PC e tente de novo se a conexão continuar ruim."), true),
        _ => new(RepairOutcome.Failed, L.T("O Windows recusou a redefinição da rede. Veja a saída."))
    };

    private async Task<RepairResult> StoreCacheAsync(RepairSession session, CancellationToken ct)
    {
        if (!ShellIsCurrentUser()) return new(RepairOutcome.Failed, OtherUserText);
        session.Step(L.T("Limpando o cache da loja"), RepairCancelMode.Now);
        var code = await StepAsync(Commands(RepairToolId.StoreCache)[0], session, true, ct);
        return code == 0
            ? new(RepairOutcome.Ok, L.T("Cache da Microsoft Store limpo."))
            : new(RepairOutcome.Warning, L.F("A ferramenta da loja terminou com o código {0}. Abra a Microsoft Store e veja se funciona.", CodeText(code)));
    }

    private async Task<RepairResult> BatteryReportAsync(RepairSession session, CancellationToken ct)
    {
        session.Step(L.T("Gerando o relatório de bateria"), RepairCancelMode.Now);
        Directory.CreateDirectory(OutputFolder);
        var file = Path.Combine(OutputFolder, "bateria.html");
        File.Delete(file);
        var code = await StepAsync(Commands(RepairToolId.BatteryReport, reportFile: file)[0], session, true, ct);
        return code == 0 && File.Exists(file)
            ? new(RepairOutcome.Ok, L.T("Relatório de bateria pronto.")) { OpenFile = file }
            : new(RepairOutcome.Failed, L.F("O Windows não gerou o relatório (código {0}).", CodeText(code)));
    }

    // ------------------------------------------------------------------------------------------------ Explorador

    private static string OtherUserText => L.T("O LiberaEspaço está aberto com outra conta. Abra com a conta que está usando o PC.");

    private Task<RepairResult> RestartExplorerAsync(RepairSession session)
    {
        session.Step(L.T("Reiniciando o Explorador"), RepairCancelMode.None);
        return Task.Run(() => InterpretShell(RestartShell(null), L.T("Explorador reiniciado.")));
    }

    private Task<RepairResult> IconCacheAsync(RepairSession session) => Task.Run(() =>
    {
        if (!ShellIsCurrentUser()) return new(RepairOutcome.Failed, OtherUserText);
        session.Step(L.T("Apagando o cache de ícones e miniaturas"), RepairCancelMode.None);
        int deleted = 0, kept = 0;
        var shell = RestartShell(() => (deleted, kept) = DeleteIconCache(LocalAppData, session.Output));
        var text = kept == 0
            ? L.T("Cache de ícones apagado. O Windows refaz conforme você usa.")
            : L.T("Cache de ícones apagado em parte: alguns arquivos estavam em uso por outros programas.");
        if (deleted == 0 && shell is (ShellRestartResult.Ok or ShellRestartResult.Elevated))
            return new(RepairOutcome.Failed, L.T("Nenhum arquivo do cache pôde ser apagado. Feche os outros programas e tente de novo."));
        var r = InterpretShell(shell, text);
        return r.Outcome == RepairOutcome.Ok && kept > 0 ? r with { Outcome = RepairOutcome.Warning } : r;
    });

    /// <summary>Apaga só iconcache_*.db, thumbcache_*.db e IconCache.db, sem entrar em subpastas.</summary>
    internal static (int Deleted, int Kept) DeleteIconCache(string localAppData, RepairOutputBuffer output)
    {
        var folder = Path.Combine(localAppData, "Microsoft", "Windows", "Explorer");
        var files = new List<string>();
        if (Directory.Exists(folder)) files.AddRange(Directory.GetFiles(folder, "iconcache_*.db").Concat(Directory.GetFiles(folder, "thumbcache_*.db")));
        if (File.Exists(Path.Combine(localAppData, "IconCache.db"))) files.Add(Path.Combine(localAppData, "IconCache.db"));
        return DeleteFiles(files, output);
    }

    private static (int Deleted, int Kept) DeleteFiles(IEnumerable<string> files, RepairOutputBuffer output)
    {
        int deleted = 0, kept = 0;
        foreach (var f in files)
        {
            try { File.Delete(f); deleted++; output.AppendLine(L.F("Apagado: {0}", f)); }
            catch (Exception ex) { kept++; output.AppendLine(L.F("Não apagado: {0} ({1})", f, ex.Message)); }
        }
        return (deleted, kept);
    }

    private static RepairResult InterpretShell(ShellRestartResult shell, string okText) => shell switch
    {
        ShellRestartResult.Ok => new(RepairOutcome.Ok, okText),
        ShellRestartResult.Elevated => new(RepairOutcome.Warning, okText + " " + L.T("Ele voltou com privilégios de administrador. Saia da conta e entre de novo para normalizar.")),
        ShellRestartResult.NotClosed => new(RepairOutcome.Failed, L.T("O Windows não deixou fechar o Explorador. Saia da conta e entre de novo.")),
        _ => new(RepairOutcome.Failed, L.T("O Explorador não voltou. Aperte Ctrl+Shift+Esc, escolha Executar nova tarefa e digite explorer."))
    };

    // ------------------------------------------------------------------------------------------------ impressão

    private async Task<RepairResult> PrintQueueAsync(RepairSession session)
    {
        var cmds = Commands(RepairToolId.PrintQueue);
        session.Step(L.T("Limpando a fila de impressão"), RepairCancelMode.None);
        var before = session.Output.Text().Length;
        await StepAsync(cmds[0], session, false, CancellationToken.None);
        var wasRunning = ServiceState(session.Output.Text()[before..]) != 1;
        int deleted = 0, kept = 0;
        // spooler já parado (ou desativado por segurança) continua como estava
        if (wasRunning)
        {
            var stop = await StepAsync(cmds[1], session, false, CancellationToken.None);
            if (stop != 0) return new(RepairOutcome.Failed, L.F("O Windows não parou o serviço de impressão (código {0}). Nada foi apagado.", CodeText(stop)));
        }
        var start = 0;
        try
        {
            var files = Directory.Exists(SpoolFolder)
                ? Directory.GetFiles(SpoolFolder).Where(f => Path.GetExtension(f).ToLowerInvariant() is ".spl" or ".shd").ToList() : [];
            (deleted, kept) = DeleteFiles(files, session.Output);
        }
        finally
        {
            if (wasRunning) start = await StepAsync(cmds[2], session, false, CancellationToken.None);
        }
        if (start != 0) return new(RepairOutcome.Failed, L.F("O serviço de impressão não voltou a iniciar (código {0}). Reinicie o PC.", CodeText(start)));
        if (kept > 0) return new(RepairOutcome.Warning, L.T("Alguns documentos não puderam ser removidos. Reinicie o PC e tente de novo."));
        return new(RepairOutcome.Ok, deleted == 0 ? L.T("A fila de impressão já estava vazia.") : L.T("Fila de impressão limpa."));
    }

    /// <summary>Estado em "sc query" (1 parado, 4 em execução) sem depender do idioma: a constante vem em inglês. 0 se não achar.</summary>
    internal static int ServiceState(string output)
    {
        var m = ServiceStateRegex().Match(output);
        return m.Success ? int.Parse(m.Groups[1].Value) : 0;
    }

    private static string DefaultSpoolFolder()
    {
        try
        {
            using var k = Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Control\Print\Printers");
            if (k?.GetValue("DefaultSpoolDirectory") is string s && Path.IsPathFullyQualified(s)) return s;
        }
        catch (Exception ex) { Log.Warn("Pasta da fila de impressão: " + ex.Message); }
        return Path.Combine(Environment.SystemDirectory, "spool", "PRINTERS");
    }

    // ------------------------------------------------------------------------------------------------ apoio

    /// <summary>Códigos pequenos em decimal; HRESULT e NTSTATUS em hexadecimal, como na documentação.</summary>
    internal static string CodeText(int code) => code is >= 0 and < 65536 ? code.ToString() : "0x" + code.ToString("X8");

    private string SaveOutput(RepairToolId id, RepairSession session, RepairResult result)
    {
        try
        {
            Directory.CreateDirectory(OutputFolder);
            foreach (var old in new DirectoryInfo(OutputFolder).GetFiles("*.txt").OrderByDescending(f => f.LastWriteTimeUtc).Skip(29)) old.Delete();
            var file = Path.Combine(OutputFolder, DateTime.Now.ToString("yyyyMMdd-HHmmss") + "-" + id + ".txt");
            File.WriteAllText(file, session.Output.Text() + Environment.NewLine + Environment.NewLine + result.Message + Environment.NewLine);
            return file;
        }
        catch (Exception ex) { Log.Warn("Saída do reparo não foi salva: " + ex.Message); return ""; }
    }

    private static async Task<int> RunProcessAsync(RepairCommand cmd, RepairSession session, bool cancellable, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        var psi = new ProcessStartInfo(cmd.FullPath)
        {
            UseShellExecute = false, CreateNoWindow = true, WorkingDirectory = Environment.SystemDirectory,
            RedirectStandardOutput = true, RedirectStandardError = true, RedirectStandardInput = true
        };
        foreach (var a in cmd.Args) psi.ArgumentList.Add(a);
        ConsoleInterrupt.AllowInChildren();
        using var p = Process.Start(psi) ?? throw new InvalidOperationException(L.T("não foi possível iniciar ") + cmd.Exe);
        // sem entrada: uma pergunta inesperada recebe fim de arquivo em vez de travar
        p.StandardInput.Close();
        var readers = Task.WhenAll(Pump(p.StandardOutput.BaseStream, session.Output), Pump(p.StandardError.BaseStream, session.Output));
        try { await p.WaitForExitAsync(cancellable ? ct : CancellationToken.None).ConfigureAwait(false); }
        catch (OperationCanceledException)
        {
            session.Phase = L.T("Cancelando…");
            session.CancelMode = RepairCancelMode.None;
            await Task.Run(() => ConsoleInterrupt.Stop(p, TimeSpan.FromSeconds(10))).ConfigureAwait(false);
            throw;
        }
        // um processo filho pode manter a saída aberta: não espera por ele
        await Task.WhenAny(readers, Task.Delay(5000)).ConfigureAwait(false);
        return p.ExitCode;
    }

    private static async Task Pump(Stream stream, RepairOutputBuffer output)
    {
        var decoder = new RepairOutputDecoder();
        var buffer = new byte[4096];
        try
        {
            int n;
            while ((n = await stream.ReadAsync(buffer).ConfigureAwait(false)) > 0) output.Append(decoder.Push(buffer.AsSpan(0, n)));
            output.Append(decoder.Flush());
        }
        catch (Exception ex) { Log.Warn("Saída do reparo interrompida: " + ex.Message); }
    }

    [GeneratedRegex(@"^[A-Za-z]:\z")] private static partial Regex DriveRegex();
    [GeneratedRegex(@":\s+([1-7])\s+[A-Z]+(?:_[A-Z]+)*\s*$", RegexOptions.Multiline)] private static partial Regex ServiceStateRegex();

    [StructLayout(LayoutKind.Sequential)]
    private struct SYSTEM_POWER_STATUS { public byte ACLineStatus, BatteryFlag, BatteryLifePercent, SystemStatusFlag; public int BatteryLifeTime, BatteryFullLifeTime; }
    [DllImport("kernel32.dll")] private static extern bool GetSystemPowerStatus(out SYSTEM_POWER_STATUS status);
}

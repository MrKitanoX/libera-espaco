using System.Text;
using LiberaEspaco.Models;

namespace LiberaEspaco.Services;

public static partial class DiagnosticsExtra
{
    static partial void Dispatch(string module, string[] args, StringBuilder sb, ref Task? task, ref bool handled)
    {
        handled = true;
        switch (module.ToLowerInvariant())
        {
            case "startup": task = StartupList(sb); break;
            case "startup-toggle": task = StartupToggle(Diagnostics.Arg(args, 0), sb); break;
            case "startup-delete": task = StartupDelete(Diagnostics.Arg(args, 0), sb); break;
            case "disk": task = Disk(Diagnostics.Arg(args, 0), sb); break;
            case "large": task = Large(Diagnostics.Arg(args, 0), Diagnostics.Arg(args, 1), Diagnostics.Arg(args, 2), sb); break;
            case "dupes": task = Dupes(Diagnostics.Arg(args, 0), sb); break;
            case "updates": task = Updates(sb); break;
            case "contextmenu": task = ContextMenu(sb); break;
            case "extensions": task = Extensions(sb); break;
            case "cleanup-analyze": task = CleanupAnalyze(sb); break;
            case "schedule-test": task = ScheduleTest(sb); break;
            case "remove-leftovers": task = RemoveLeftovers(Diagnostics.Arg(args, 0), sb); break;
            case "restore": task = Restore(Diagnostics.Arg(args, 0), sb); break;
            case "speedtest": task = InternetDiagnostics.RunAsync(args, sb); break;
            case "diskhealth": task = DiskHealthDiagnostics.RunAsync(args, sb); break;
            case "dns": task = DnsDiagnostics.RunAsync(sb); break;
            case "system": task = SystemInfoDiagnostics.RunAsync(args, sb); break;
            case "repair": task = RepairDiagnostics.RunAsync(args, sb); break;
            case "drivers": task = DriversDiagnostics.RunAsync(args, sb); break;
            case "diskbench": task = DiskBenchmarkDiagnostics.RunAsync(args, sb); break;
            case "tray":
                task = RenderDiagnostics.TrayAsync(args[0], sb);
                break;
            case "move-roundtrip":
                // --diag move-roundtrip <pasta> <destino>: leva a pasta e traz de volta. Só para pastas de teste.
                task = Task.Run(() =>
                {
                    var sw = System.Diagnostics.Stopwatch.StartNew();
                    sb.AppendLine("recusa: " + (MoveFolderService.WhyNot(args[0]) ?? "nenhuma"));
                    var m = MoveFolderService.Move(args[0], args[1], null, CancellationToken.None);
                    sb.AppendLine("foi: " + Format.Bytes(m.Bytes) + " em " + sw.ElapsedMilliseconds + " ms, etapa " + m.Stage + ", atalho para " + new DirectoryInfo(args[0]).LinkTarget);
                    sw.Restart();
                    MoveFolderService.MoveBack(m, null, CancellationToken.None);
                    sb.AppendLine("voltou em " + sw.ElapsedMilliseconds + " ms, atalho: " + (new DirectoryInfo(args[0]).LinkTarget ?? "não") + ", registro: " + MoveFolderService.Load().Count);
                });
                break;
            case "history": task = SpaceHistoryDiagnostics.RunAsync(args, sb); break;
            case "render": task = RenderDiagnostics.RunAsync(args, sb); break;
            case "orphans": task = Orphans(Diagnostics.Arg(args, 0), sb); break;
            case "recycle":
            {
                // --diag recycle <caminhos…>: mesmo caminho do botão "Mover para a Lixeira", só nos caminhos informados
                var (ok, bytes, failed) = ViewModels.RecycleHelper.Send(args.Select(a => (a, 0L, (Action<bool, string>)((done, msg) => sb.AppendLine((done ? "OK    " : "FALHA ") + a + " | " + msg)))), "Sobras antigas");
                sb.AppendLine(ok + " movidos, " + failed + " falhas");
                break;
            }
            case "orphan-why": task = OrphanService.ExplainAsync(args.Skip(1), int.TryParse(Diagnostics.Arg(args, 0), out var d) ? d : 180).ContinueWith(t => { sb.Append(t.Result); }); break;
            default: handled = false; break;
        }
    }

    private static async Task StartupList(StringBuilder sb)
    {
        var items = await StartupService.LoadAsync();
        sb.AppendLine(items.Count + " itens");
        foreach (var g in items.GroupBy(i => i.Group))
        {
            sb.AppendLine("== " + g.Key);
            foreach (var i in g.OrderBy(i => i.Name))
                sb.AppendLine("  [" + (i.IsEnabled ? "ON " : "OFF") + "] " + i.Name + " | " + i.PublisherText + " | " + i.SourceText + (i.TargetExists ? "" : " | ARQUIVO NÃO EXISTE") + (i.CanToggle ? "" : " | requer admin") + "\n        " + i.Command);
        }
    }

    private static async Task StartupToggle(string name, StringBuilder sb)
    {
        var item = (await StartupService.LoadAsync()).FirstOrDefault(i => i.Name.Equals(name, StringComparison.OrdinalIgnoreCase));
        if (item is null) { sb.AppendLine("não encontrado: " + name); return; }
        sb.AppendLine("antes: " + (item.IsEnabled ? "ativado" : "desativado") + " (" + item.SourceText + ")");
        var err = StartupService.SetEnabled(item, !item.IsEnabled);
        sb.AppendLine(err is null ? "alterado" : "ERRO: " + err);
        var after = (await StartupService.LoadAsync()).First(i => i.Name.Equals(name, StringComparison.OrdinalIgnoreCase) && i.Source == item.Source);
        sb.AppendLine("depois: " + (after.IsEnabled ? "ativado" : "desativado"));
        if (item.ApprovedKey.Length > 0)
        {
            using var k = RegistryPath.Open(item.ApprovedKey);
            if (k?.GetValue(item.ValueName) is byte[] b) sb.AppendLine("StartupApproved: " + BitConverter.ToString(b));
        }
    }

    private static async Task StartupDelete(string name, StringBuilder sb)
    {
        var item = (await StartupService.LoadAsync()).FirstOrDefault(i => i.Name.Equals(name, StringComparison.OrdinalIgnoreCase));
        if (item is null) { sb.AppendLine("não encontrado: " + name); return; }
        var err = StartupService.Delete(item);
        sb.AppendLine(err is null ? "excluído: " + item.Name + " (" + item.SourceText + ")" : "ERRO: " + err);
        sb.AppendLine("ainda existe: " + (await StartupService.LoadAsync()).Any(i => i.Name.Equals(name, StringComparison.OrdinalIgnoreCase)));
    }

    private static async Task Disk(string path, StringBuilder sb)
    {
        var progress = new DiskScanProgress();
        var sw = System.Diagnostics.Stopwatch.StartNew();
        var root = await DiskService.ScanAsync(path, progress, CancellationToken.None);
        sb.AppendLine(path + ": " + root.SizeText + ", " + root.FileCount.ToString("N0") + " arquivos, " + root.FolderCount.ToString("N0") + " pastas, " + sw.Elapsed.TotalSeconds.ToString("0.0") + " s");
        foreach (var c in root.Children.Take(15))
            sb.AppendLine("  " + c.SizeText.PadLeft(10) + "  " + c.PercentText.PadLeft(6) + "  " + (c.IsDirectory ? "[pasta] " : c.IsAggregate ? "[resto] " : "") + c.Name);
        var big = root.Children.FirstOrDefault(c => c.IsDirectory);
        if (big is not null)
        {
            sb.AppendLine("dentro de " + big.FullPath + ":");
            foreach (var c in big.Children.Take(6)) sb.AppendLine("    " + c.SizeText.PadLeft(10) + "  " + c.Name);
        }
        sb.AppendLine("soma dos filhos = raiz: " + (root.Children.Sum(c => c.Size) == root.Size));
    }

    private static async Task Large(string folder, string minMb, string days, StringBuilder sb)
    {
        var hits = await LargeFilesService.ScanAsync([folder], (long.TryParse(minMb, out var m) ? m : 50) << 20, int.TryParse(days, out var d) ? d : 0, "all", null, CancellationToken.None);
        sb.AppendLine(hits.Count + " arquivos, " + Format.Bytes(hits.Sum(h => h.Size)));
        foreach (var h in hits.Take(15)) sb.AppendLine("  " + h.SizeText.PadLeft(10) + "  " + h.KindText.PadRight(16) + h.AgeText.PadRight(10) + h.Path);
    }

    private static async Task Dupes(string folder, StringBuilder sb)
    {
        var sw = System.Diagnostics.Stopwatch.StartNew();
        var groups = await DuplicateService.ScanAsync([folder], 1, true, null, CancellationToken.None);
        sb.AppendLine(groups.Count + " grupos, " + Format.Bytes(groups.Sum(g => g.Recoverable)) + " recuperáveis, " + sw.Elapsed.TotalSeconds.ToString("0.0") + " s");
        DuplicateService.AutoSelect(groups, "oldest");
        foreach (var g in groups.Take(10))
        {
            sb.AppendLine("  " + g.Header);
            foreach (var f in g.Files) sb.AppendLine("     [" + (f.IsSelected ? "x" : " ") + "] " + f.Path);
        }
    }

    private static async Task Updates(StringBuilder sb)
    {
        var r = await UpdatesService.ListAsync(false, false, CancellationToken.None);
        sb.AppendLine("winget ausente: " + r.WingetMissing + " | termos pendentes: " + r.NeedsAgreement + " | erro: " + r.Error);
        foreach (var i in r.Items) sb.AppendLine("  " + i.Name + " | " + i.Id + " | " + i.VersionText + (i.ExplicitOnly ? " | fixado" : ""));
    }

    private static async Task ContextMenu(StringBuilder sb)
    {
        var items = await ContextMenuService.LoadAsync();
        sb.AppendLine(items.Count + " itens, " + items.Count(i => !i.IsMicrosoft) + " de terceiros");
        foreach (var i in items.Where(i => !i.IsMicrosoft))
            sb.AppendLine("  [" + (i.IsEnabled ? "ON " : "OFF") + "] " + i.Name + " | " + i.TypeText + " | " + i.PublisherText + " | " + i.Locations + (i.CanToggle ? "" : " | requer admin") + "\n        " + i.Command);
    }

    private static async Task Extensions(StringBuilder sb)
    {
        var items = await BrowserExtensionsService.LoadAsync();
        sb.AppendLine(items.Count + " extensões");
        foreach (var e in items)
            sb.AppendLine("  " + e.Where + " | " + e.Name + " " + e.Version + " | " + e.StateText + " | " + e.InstallSource + (e.HasRisk ? " | " + e.RiskText : ""));
    }

    private static async Task CleanupAnalyze(StringBuilder sb)
    {
        var cats = CleanupService.BuildCategories();
        await CleanupService.AnalyzeAsync(cats, CancellationToken.None);
        foreach (var g in cats.GroupBy(c => c.Group))
        {
            sb.AppendLine("== " + g.Key);
            foreach (var c in g) sb.AppendLine("  " + (c.IsSelected ? "[x] " : "[ ] ") + c.Name.PadRight(52) + c.SizeText + (c.IsAvailable ? "" : "  (requer admin)"));
        }
        var running = CleanupService.RunningProcesses(["chrome", "msedge", "brave", "opera", "vivaldi", "firefox"]);
        sb.AppendLine("navegadores abertos: " + (running.Count == 0 ? "nenhum" : string.Join(", ", running)));
    }

    private static Task ScheduleTest(StringBuilder sb)
    {
        var s = new ScheduleSettings { Enabled = true, Frequency = "weekly", Day = 0, Time = "12:30", Categories = ["thumbs"] };
        var err = ScheduledCleanup.CreateTask(s);
        sb.AppendLine("criar: " + (err ?? "ok") + " | " + ScheduledCleanup.Describe(s));
        sb.AppendLine("existe: " + ScheduledCleanup.TaskExists());
        var (code, xml) = ProcessUtil.Run("schtasks.exe", "/Query /TN \"" + ScheduledCleanup.TaskName + "\" /XML", 20000);
        foreach (var tag in new[] { "<Command>", "<Arguments>", "<RunLevel>", "<StartWhenAvailable>", "<DaysOfWeek>", "<StartBoundary>" })
        {
            var i = xml.IndexOf(tag, StringComparison.Ordinal);
            if (i >= 0) sb.AppendLine("  " + xml[i..Math.Min(xml.Length, xml.IndexOf('\n', i) is var n && n > i ? n : xml.Length)].Trim());
        }
        var del = ScheduledCleanup.DeleteTask();
        sb.AppendLine("excluir: " + (del ?? "ok") + " | existe depois: " + ScheduledCleanup.TaskExists());
        return Task.CompletedTask;
    }

    /// <summary>Só para testes com programas descartáveis: varre e remove os itens de confiança alta e média.</summary>
    private static async Task RemoveLeftovers(string appName, StringBuilder sb)
    {
        var apps = await InstalledAppsService.GetProgramsAsync();
        var app = apps.FirstOrDefault(a => a.Name.Equals(appName, StringComparison.OrdinalIgnoreCase));
        if (app is null) { sb.AppendLine("não encontrado: " + appName); return; }
        var items = (await LeftoverScanner.ScanAsync(app, null, CancellationToken.None)).Where(i => i.Confidence != Confidence.Low).ToList();
        var summary = await RemovalService.RemoveAsync(items, false, app.Name, null, CancellationToken.None);
        sb.AppendLine("removidos " + summary.Removed + " (Lixeira: " + summary.Recycled + "), falhas " + summary.Failed + ", agendados " + summary.Scheduled);
        sb.AppendLine("backup: " + summary.BackupFolder);
        foreach (var i in items) sb.AppendLine("  " + i.Status.PadRight(26) + i.KindText + " | " + i.Display);
    }

    private static async Task Orphans(string days, StringBuilder sb)
    {
        var sw = System.Diagnostics.Stopwatch.StartNew();
        var items = await OrphanService.ScanAsync(int.TryParse(days, out var d) ? d : 180, true, true, true, true, null, CancellationToken.None);
        sb.AppendLine(items.Count + " sobras, " + Format.Bytes(items.Sum(i => i.Size)) + ", " + sw.Elapsed.TotalSeconds.ToString("0.0") + " s");
        foreach (var g in items.GroupBy(i => i.Area))
        {
            sb.AppendLine("== " + g.Key);
            foreach (var i in g)
                sb.AppendLine("  [" + i.Confidence + (i.IsSelected ? "/x" : "/ ") + "] " + i.KindText.PadRight(19) + (i.SizeText).PadLeft(10) + "  " + i.Path + Environment.NewLine + "        " + i.Reason + " | " + i.ActivityText);
        }
    }

    /// <summary>--diag restore "pasta da sessão": restaura todos os itens restauráveis.</summary>
    private static Task Restore(string folderName, StringBuilder sb)
    {
        var s = BackupService.LoadSessions().FirstOrDefault(x => Path.GetFileName(x.Folder).Equals(folderName, StringComparison.OrdinalIgnoreCase) || x.Folder.Equals(folderName, StringComparison.OrdinalIgnoreCase));
        if (s is null) { sb.AppendLine("sessão não encontrada: " + folderName); return Task.CompletedTask; }
        foreach (var i in s.Items.Where(i => i.CanRestore))
        {
            var (ok, msg) = BackupService.Restore(i);
            sb.AppendLine((ok ? "OK    " : "FALHA ") + i.KindText + " | " + i.Title + " | " + msg);
        }
        return Task.CompletedTask;
    }
}

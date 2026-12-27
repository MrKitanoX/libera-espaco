using System.Security;
using System.Security.Principal;
using System.Text;
using LiberaEspaco.Models;

namespace LiberaEspaco.Services;

/// <summary>Limpeza automática: tarefa agendada que executa "LiberaEspaco.exe --auto-clean" com as categorias salvas.</summary>
public static class ScheduledCleanup
{
    public const string TaskName = @"\LiberaEspaco\Limpeza automatica";

    private static readonly string[] DayNames = ["Sunday", "Monday", "Tuesday", "Wednesday", "Thursday", "Friday", "Saturday"];
    public static readonly string[] DayLabels = [L.T("domingo"), L.T("segunda-feira"), L.T("terça-feira"), L.T("quarta-feira"), L.T("quinta-feira"), L.T("sexta-feira"), L.T("sábado")];

    public static bool TaskExists() => TaskExists(TaskName);

    internal static bool TaskExists(string taskName)
    {
        var (code, _) = ProcessUtil.Run("schtasks.exe", "/Query /TN \"" + taskName + "\"", 20000);
        return code == 0;
    }

    public static string Describe(ScheduleSettings s)
    {
        var d = Math.Clamp(s.Day, 0, 6);
        var when = s.Frequency switch
        {
            "daily" => L.T("todos os dias"),
            "monthly" => L.T("todo dia ") + Math.Clamp(s.Day, 1, 28) + L.T(" do mês"),
            _ => (d is 0 or 6 ? L.T("todo ") : L.T("toda ")) + DayLabels[d]
        };
        return when + L.T(" às ") + s.Time;
    }

    /// <summary>Cria (ou substitui) a tarefa. Retorna mensagem de erro, ou null em caso de sucesso.</summary>
    public static string? CreateTask(ScheduleSettings s)
    {
        if (!TimeSpan.TryParse(s.Time, out var time)) time = new TimeSpan(12, 0, 0);

        var start = DateTime.Today.Add(time);
        if (start < DateTime.Now) start = start.AddDays(1);
        string schedule = s.Frequency switch
        {
            "daily" => "<ScheduleByDay><DaysInterval>1</DaysInterval></ScheduleByDay>",
            "monthly" => "<ScheduleByMonth><DaysOfMonth><Day>" + Math.Clamp(s.Day, 1, 28) + "</Day></DaysOfMonth><Months>" +
                         string.Concat(new[] { "January", "February", "March", "April", "May", "June", "July", "August", "September", "October", "November", "December" }.Select(m => "<" + m + "/>")) +
                         "</Months></ScheduleByMonth>",
            _ => "<ScheduleByWeek><DaysOfWeek><" + DayNames[Math.Clamp(s.Day, 0, 6)] + "/></DaysOfWeek><WeeksInterval>1</WeeksInterval></ScheduleByWeek>"
        };
        var error = Register(TaskName, "Limpeza automática de temporários e caches configurada no LiberaEspaço.", "--auto-clean", start, schedule, "PT2H");
        if (error is null) Log.Info("Limpeza automática agendada: " + Describe(s) + (ViewModels.MainViewModel.IsElevated ? "" : " (sem privilégios elevados)"));
        return error;
    }

    /// <summary>Cria (ou substitui) uma tarefa que abre este programa com o argumento informado. Devolve o erro, ou null.</summary>
    internal static string? Register(string taskName, string description, string argument, DateTime start, string schedule, string timeLimit)
    {
        var exe = Environment.ProcessPath ?? "";
        if (exe.Length == 0 || !File.Exists(exe)) return L.T("não foi possível localizar o executável");
        var elevated = ViewModels.MainViewModel.IsElevated;
        string sid;
        using (var id = WindowsIdentity.GetCurrent()) sid = id.User?.Value ?? "";

        var xml =
            "<?xml version=\"1.0\" encoding=\"UTF-16\"?>\n" +
            "<Task version=\"1.2\" xmlns=\"http://schemas.microsoft.com/windows/2004/02/mit/task\">\n" +
            "  <RegistrationInfo><Author>LiberaEspaço</Author><Description>" + SecurityElement.Escape(description) + "</Description></RegistrationInfo>\n" +
            "  <Triggers><CalendarTrigger><StartBoundary>" + start.ToString("yyyy-MM-ddTHH:mm:ss") + "</StartBoundary><Enabled>true</Enabled>" + schedule + "</CalendarTrigger></Triggers>\n" +
            "  <Principals><Principal id=\"Author\"><UserId>" + sid + "</UserId><LogonType>InteractiveToken</LogonType><RunLevel>" + (elevated ? "HighestAvailable" : "LeastPrivilege") + "</RunLevel></Principal></Principals>\n" +
            "  <Settings><MultipleInstancesPolicy>IgnoreNew</MultipleInstancesPolicy><DisallowStartIfOnBatteries>false</DisallowStartIfOnBatteries><StopIfGoingOnBatteries>false</StopIfGoingOnBatteries>" +
            "<StartWhenAvailable>true</StartWhenAvailable><RunOnlyIfNetworkAvailable>false</RunOnlyIfNetworkAvailable><IdleSettings><StopOnIdleEnd>false</StopOnIdleEnd><RestartOnIdle>false</RestartOnIdle></IdleSettings>" +
            "<AllowStartOnDemand>true</AllowStartOnDemand><Enabled>true</Enabled><Hidden>false</Hidden><ExecutionTimeLimit>" + timeLimit + "</ExecutionTimeLimit><Priority>7</Priority></Settings>\n" +
            "  <Actions Context=\"Author\"><Exec><Command>" + SecurityElement.Escape(exe) + "</Command><Arguments>" + argument + "</Arguments></Exec></Actions>\n" +
            "</Task>\n";

        var tmp = Path.Combine(Path.GetTempPath(), "libera-espaco-task-" + Guid.NewGuid().ToString("N") + ".xml");
        try
        {
            File.WriteAllText(tmp, xml, Encoding.Unicode);
            var (code, output) = ProcessUtil.Run("schtasks.exe", "/Create /TN \"" + taskName + "\" /XML \"" + tmp + "\" /F", 30000);
            if (code != 0) return output.Trim().Length > 0 ? output.Trim() : "schtasks retornou " + code;
            return null;
        }
        finally { try { File.Delete(tmp); } catch { } }
    }

    public static string? DeleteTask()
    {
        var error = Unregister(TaskName);
        if (error is null) Log.Info("Limpeza automática desativada.");
        return error;
    }

    internal static string? Unregister(string taskName)
    {
        if (!TaskExists(taskName)) return null;
        var (code, output) = ProcessUtil.Run("schtasks.exe", "/Delete /TN \"" + taskName + "\" /F", 30000);
        if (code != 0) return output.Trim();
        ProcessUtil.Run("schtasks.exe", "/Delete /TN \"\\LiberaEspaco\" /F", 10000); // pasta vazia (ignora erro)
        return null;
    }

    /// <summary>Executado pela tarefa (sem interface). Com dryRun, só analisa e informa o que seria limpo.</summary>
    public static async Task<string> RunAsync(bool dryRun)
    {
        var sb = new StringBuilder();
        var s = SettingsService.Current.Schedule;
        var ids = new HashSet<string>(s.Categories, StringComparer.OrdinalIgnoreCase);
        var categories = CleanupService.BuildCategories().Where(c => ids.Contains(c.Id) && c.IsAvailable).ToList();
        sb.AppendLine((dryRun ? "Simulação" : "Limpeza automática") + " em " + DateTime.Now.ToString("dd/MM/yyyy HH:mm"));
        if (categories.Count == 0)
        {
            sb.AppendLine("Nenhuma categoria configurada (ou todas exigem administrador).");
            return sb.ToString();
        }

        await CleanupService.AnalyzeAsync(categories, CancellationToken.None);
        foreach (var c in categories) sb.AppendLine("  • " + c.Name + ": " + c.SizeText);
        if (dryRun)
        {
            sb.AppendLine("Total que seria liberado: " + Format.Bytes(categories.Sum(c => c.SizeBytes)));
            return sb.ToString();
        }

        var r = await CleanupService.CleanAsync(categories, null, CancellationToken.None);
        var summary = Format.Bytes(r.BytesFreed) + L.T(" liberados, ") + r.FilesDeleted + L.T(" arquivos apagados") + (r.FilesSkipped > 0 ? ", " + r.FilesSkipped + L.T(" em uso pulados") : "");
        sb.AppendLine("Resultado: " + summary);
        s.LastRun = DateTime.Now;
        s.LastResult = summary;
        SettingsService.AddCleaned(r.BytesFreed);
        Log.Info("Limpeza automática: " + summary);
        if (SettingsService.Current.NotifyAutoClean)
            await Native.TrayNotification.ShowAsync(L.T("Limpeza automática concluída"),
                L.F("{0} liberados ({1} arquivos apagados).", Format.Bytes(r.BytesFreed), r.FilesDeleted) +
                (r.FilesSkipped > 0 ? " " + L.P(r.FilesSkipped, "{0} arquivo em uso foi pulado.", "{0} arquivos em uso foram pulados.") : ""));
        return sb.ToString();
    }
}

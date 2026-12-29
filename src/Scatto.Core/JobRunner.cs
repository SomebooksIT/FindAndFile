using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;

namespace Scatto.Core;

/// <summary>Affida ogni operazione a un processo separato e ricorda quelle da annullare. Va usato da un solo thread.</summary>
/// <param name="folder">Dove stanno i registri: quelli rimasti da un arresto anomalo si possono ancora annullare.</param>
public sealed class JobRunner(string folder, string executable) : IDisposable
{
    public const string Argument = "--operazione";

    readonly List<JobLog> history = LoadHistory(folder);
    readonly List<Task> running = [];
    JobLog? refused;

    public event Action? Changed;

    public int Running => running.Count;
    /// <summary>L'operazione che "Annulla" annullerebbe adesso.</summary>
    public JobLog? Last => history.Count > 0 ? history[^1] : null;

    public async Task<JobLog> RunAsync(FileJob job)
    {
        var work = Task.Run(() => RunProcess(job));
        running.Add(work);
        Changed?.Invoke();
        try
        {
            var log = await work;
            if (job.Kind != JobKind.Undo && log.Done.Any()) history.Add(log);
            return log;
        }
        finally
        {
            running.Remove(work);
            Changed?.Invoke();
        }
    }

    /// <summary>Annulla l'ultima operazione. Se è rifiutato si può rimediare e riprovare una volta, poi tocca a quella precedente. Null se non c'è nulla.</summary>
    public async Task<JobLog?> UndoAsync()
    {
        if (Last is not { } last) return null;
        var place = history.Count - 1;
        history.RemoveAt(place); // subito: un secondo Ctrl+Z impaziente non deve ripetere lo stesso annullamento
        var log = await RunAsync(new(JobKind.Undo, [], UndoOf: last.File));
        var retry = !log.Done.Any() && last.CanUndo(out _) && refused != last;
        if (retry) history.Insert(Math.Min(place, history.Count), last);
        refused = retry ? last : null;
        Changed?.Invoke();
        return log;
    }

    public Task IdleAsync() => Task.WhenAll(running);

    /// <summary>Uscita normale: il registro vale solo fino a qui.</summary>
    public void Dispose()
    {
        if (running.Count > 0 || !Directory.Exists(folder)) return;
        foreach (var file in Directory.GetFiles(folder, "*.jsonl"))
        {
            try { File.Delete(file); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        }
    }

    JobLog RunProcess(FileJob job)
    {
        var log = JobLog.Create(folder, job);
        try
        {
            using var process = Process.Start(new ProcessStartInfo(executable, [Argument, log.File]) { UseShellExecute = false })!;
            AllowSetForegroundWindow(process.Id); // le domande di Windows devono comparire davanti
            process.WaitForExit();
        }
        catch (Win32Exception) { log.Finish(new(true, T("Non riesco ad avviare l'operazione. Reinstalla FindAndFile o controlla l'antivirus.", "The operation could not start. Reinstall FindAndFile or check your antivirus."))); }
        log = JobLog.Load(log.File)!;
        if (log.End is null) log.Finish(new(true, T("L'operazione si è interrotta di colpo: controlla la cartella di destinazione.", "The operation stopped suddenly: check the destination folder.")));
        return log;
    }

    static List<JobLog> LoadHistory(string folder)
    {
        if (!Directory.Exists(folder)) return [];
        var logs = new List<JobLog>();
        foreach (var file in Directory.GetFiles(folder, "*.jsonl").Order(StringComparer.Ordinal))
        {
            try { if (JobLog.Load(file) is { Job.Kind: not JobKind.Undo } log && log.Done.Any()) logs.Add(log); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        }
        return logs;
    }

    [DllImport("user32.dll")] static extern bool AllowSetForegroundWindow(int processId);
}

using System.IO.Enumeration;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Scatto.Core;

/// <summary>Uno spostamento che annulla un passo.</summary>
/// <param name="To">Null se l'elemento va nel cestino.</param>
sealed record UndoMove(string From, string? To, bool FromBin = false);

/// <summary>
/// Il registro di un'operazione: un file con la richiesta, ogni passo appena compiuto e la fine.
/// È insieme ordine di lavoro, esito e memoria per "Annulla", e resta leggibile anche se un processo si interrompe.
/// </summary>
public sealed class JobLog
{
    sealed record Line(FileJob? Job = null, JobStep? Step = null, IReadOnlyDictionary<string, string>? Prints = null, JobEnd? End = null);

    static readonly JsonSerializerOptions Format = new() { DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull, Converters = { new JsonStringEnumConverter() } };

    readonly List<JobStep> steps = [];
    Dictionary<string, string> prints = new(StringComparer.OrdinalIgnoreCase);

    JobLog(string file, FileJob job) => (File, Job) = (file, job);

    public string File { get; }
    public FileJob Job { get; }
    public IReadOnlyList<JobStep> Steps => steps;
    public IEnumerable<JobStep> Done => steps.Where(s => s.Error is null);
    /// <summary>Null se l'operazione è ancora in corso o si è interrotta di colpo.</summary>
    public JobEnd? End { get; private set; }

    public static JobLog Create(string folder, FileJob job)
    {
        Directory.CreateDirectory(folder);
        // Il nome ordina i registri nel tempo, anche dopo un riavvio.
        var log = new JobLog(Path.Combine(folder, $"{DateTime.UtcNow.Ticks:D19}-{Guid.NewGuid():N}.jsonl"), job);
        log.Write(new(Job: job));
        return log;
    }

    /// <summary>Null se il file non contiene nemmeno la richiesta.</summary>
    public static JobLog? Load(string file)
    {
        JobLog? log = null;
        string text;
        using (var reader = new StreamReader(new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))) text = reader.ReadToEnd();
        foreach (var row in text.Split('\n', StringSplitOptions.RemoveEmptyEntries))
        {
            Line? line;
            try { line = JsonSerializer.Deserialize<Line>(row, Format); }
            catch (JsonException) { break; } // riga rimasta a metà
            if (line?.Job is { } job) log ??= new(file, job);
            if (log is null) return null;
            if (line?.Step is { } step) log.steps.Add(step);
            if (line?.Prints is { } prints) log.prints = new(prints, StringComparer.OrdinalIgnoreCase);
            if (line?.End is { } end) log.End = end;
        }
        return log;
    }

    internal void Add(JobStep step)
    {
        steps.Add(step);
        Write(new(Step: step));
    }

    internal void Finish(JobEnd end)
    {
        prints = new(StringComparer.OrdinalIgnoreCase);
        if (Job.Kind is not (JobKind.Recycle or JobKind.Delete or JobKind.Undo))
            foreach (var step in Done)
                if (step.Result is { } result) prints[result] = Print(result, content: Job.Kind is not (JobKind.Move or JobKind.Rename));
        Write(new(Prints: prints));
        End = end;
        Write(new(End: end));
    }

    void Write(Line line)
    {
        using var stream = new FileStream(File, FileMode.Append, FileAccess.Write, FileShare.ReadWrite, 4096, FileOptions.WriteThrough);
        stream.Write(Encoding.UTF8.GetBytes(JsonSerializer.Serialize(line, Format) + "\n"));
    }

    /// <summary>L'esito in parole semplici.</summary>
    public string Describe()
    {
        var done = Done.ToList();
        if (done.Count == 0)
            return End is { Error: { } reason } ? T("Non fatto. ", "Not done. ") + reason : End is { Aborted: false } ? T("Niente da fare: gli elementi sono già lì.", "Nothing to do: the items are already there.") : T("Operazione interrotta.", "Operation stopped.");
        var first = done[0];
        var many = done.Count > 1 ? T($"{Number(done.Count)} elementi", $"{Number(done.Count)} items") : null;
        var name = Quoted(FileOperations.NameOf(first.Source));
        var target = Quoted(FileOperations.NameOf(Job.Target ?? ""));
        var text = Job.Kind switch
        {
            JobKind.Copy => many is null ? T($"Copia di {name} creata in {target}.", $"Copy of {name} created in {target}.") : T($"{many} copiati in {target}.", $"{many} copied to {target}."),
            JobKind.Move => many is null ? T($"{name} ora è in {target}.", $"{name} is now in {target}.") : T($"{many} ora sono in {target}.", $"{many} are now in {target}."),
            JobKind.Rename => T($"{name} ora si chiama «{FileOperations.NameOf(first.Result!)}».", $"{name} is now called “{FileOperations.NameOf(first.Result!)}”."),
            JobKind.NewFolder => T($"Cartella {name} creata.", $"Folder {name} created."),
            JobKind.NewFile => T($"File {name} creato.", $"File {name} created."),
            JobKind.Recycle when done.All(s => s.Result is not null) => many is null ? T($"{name} è nel cestino.", $"{name} is in the Recycle Bin.") : T($"{many} sono nel cestino.", $"{many} are in the Recycle Bin."),
            JobKind.Recycle => many is null ? T($"{name} eliminato. Lo trovi nel cestino di OneDrive sul web.", $"{name} deleted. You can find it in the OneDrive recycle bin on the web.")
                : T($"{many} eliminati. Quelli solo online sono nel cestino di OneDrive sul web.", $"{many} deleted. The online-only ones are in the OneDrive recycle bin on the web."),
            JobKind.Delete => many is null ? T($"{name} eliminato per sempre.", $"{name} permanently deleted.") : T($"{many} eliminati per sempre.", $"{many} permanently deleted."),
            _ => End?.Error is null ? T("Annullato: tutto è tornato com'era.", "Undone: everything is back as it was.") : T("Annullato solo in parte.", "Only partly undone."),
        };
        return End?.Error is { } error ? T($"{text} Attenzione: {error}", $"{text} Warning: {error}") : text;
    }

    /// <summary>Il nome del comando che la annulla.</summary>
    public string UndoText => Job.Kind switch
    {
        JobKind.Copy => T("Annulla copia", "Undo copy"),
        JobKind.Move => T("Annulla spostamento", "Undo move"),
        JobKind.Rename => T("Annulla rinomina", "Undo rename"),
        JobKind.NewFolder or JobKind.NewFile => T("Annulla creazione", "Undo creation"),
        _ => T("Annulla eliminazione", "Undo delete"),
    };

    /// <summary>Dove si trova adesso ciò che stava in <paramref name="path"/>: lo stesso posto, un altro, o null se non c'è più.</summary>
    internal string? NewPlaceOf(string path)
    {
        if (Job.Kind is JobKind.Copy or JobKind.NewFile or JobKind.NewFolder) return path;
        foreach (var step in Done)
            if (CloudFolders.IsInside(path, [step.Source]))
                return step.Result is null || step.Result.Contains(@"\$Recycle.Bin\", StringComparison.OrdinalIgnoreCase) ? null
                    : step.Result + path.TrimEnd('\\')[step.Source.TrimEnd('\\').Length..];
        return path;
    }

    /// <summary>Se si può annullare, senza guardare il disco. Il motivo è una frase da mostrare.</summary>
    public bool CanUndo(out string why)
    {
        why = Job.Kind is JobKind.Delete ? T("Un'eliminazione definitiva non si può annullare.", "A permanent deletion cannot be undone.")
            : Job.Kind is JobKind.Undo || !Done.Any() ? T("Non c'è nulla da annullare.", "There is nothing to undo.")
            : Done.Any(s => s.Existed) ? T("L'operazione ha unito o sostituito elementi che c'erano già: annullarla potrebbe eliminare i tuoi file.", "The operation merged or replaced items that were already there: undoing it could delete your files.")
            : Job.Kind is JobKind.Recycle && Done.Any(s => s.Result is null) ? T("Alcuni elementi non sono passati dal cestino del PC. Se erano su OneDrive, li trovi nel cestino di OneDrive sul web.", "Some items did not go through this PC's Recycle Bin. If they were on OneDrive, look in the OneDrive recycle bin on the web.")
            : Job.Kind is not JobKind.Recycle && End is null ? T("L'operazione si è interrotta di colpo: controlla a mano la cartella di destinazione.", "The operation stopped suddenly: check the destination folder yourself.")
            : "";
        return why.Length == 0;
    }

    /// <summary>Che cosa fare per annullare. Se una sola verifica fallisce non si fa nulla.</summary>
    internal IReadOnlyList<UndoMove> PlanUndo(out string why)
    {
        if (!CanUndo(out why)) return [];
        var moves = new List<UndoMove>();
        foreach (var (source, result, _, _, _) in Done.Reverse())
        {
            var name = FileOperations.NameOf(source);
            var fromBin = Job.Kind == JobKind.Recycle;
            if (!System.IO.File.Exists(result) && !Directory.Exists(result))
                why = fromBin ? T($"«{name}» non è più nel cestino.", $"“{name}” is no longer in the Recycle Bin.") : T($"«{FileOperations.NameOf(result!)}» non è più dove l'avevo messo.", $"“{FileOperations.NameOf(result!)}” is no longer where it was put.");
            else if (Job.Kind is JobKind.Copy or JobKind.NewFile or JobKind.NewFolder)
            {
                if (Print(result!, content: true) != prints.GetValueOrDefault(result!)) why = T($"«{FileOperations.NameOf(result!)}» è cambiato dopo l'operazione: non lo elimino.", $"“{FileOperations.NameOf(result!)}” changed after the operation: it will not be deleted.");
                moves.Add(new(result!, null));
            }
            else
            {
                if (!fromBin && Print(result!, content: false) != prints.GetValueOrDefault(result!)) why = T($"«{FileOperations.NameOf(result!)}» è cambiato dopo l'operazione.", $"“{FileOperations.NameOf(result!)}” changed after the operation.");
                else if (!Directory.Exists(Path.GetDirectoryName(source))) why = T($"La cartella in cui si trovava «{name}» non c'è più.", $"The folder that contained “{name}” is gone.");
                else if ((System.IO.File.Exists(source) || Directory.Exists(source)) && !string.Equals(source, result, StringComparison.OrdinalIgnoreCase))
                    why = T($"Al posto originale c'è già un altro «{name}».", $"There is already another “{name}” in the original place.");
                moves.Add(new(result!, source, fromBin));
            }
            if (why.Length > 0) return [];
        }
        return moves;
    }

    /// <summary>L'impronta di un elemento, senza aprirlo. Con <paramref name="content"/>, di una cartella conta tutto ciò che contiene.</summary>
    static string Print(string path, bool content)
    {
        try
        {
            if (new FileInfo(path) is { Exists: true } file) return $"{file.Length}:{file.LastWriteTimeUtc.Ticks}";
            var folder = new DirectoryInfo(path);
            if (!content) return $"cartella:{folder.CreationTimeUtc.Ticks}";
            var lines = new FileSystemEnumerable<string>(path,
                (ref FileSystemEntry e) => $"{e.ToSpecifiedFullPath()}|{(e.IsDirectory ? -1 : e.Length)}|{(e.IsDirectory ? 0 : e.LastWriteTimeUtc.Ticks)}",
                new EnumerationOptions { RecurseSubdirectories = true, AttributesToSkip = 0, IgnoreInaccessible = false })
                { ShouldRecursePredicate = FolderReader.IsNotLink }.Order(StringComparer.Ordinal);
            return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(string.Join('\n', lines))));
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return "illeggibile " + Guid.NewGuid(); } // mai uguale: nel dubbio non si annulla
    }
}

/// <summary>Esegue il lavoro descritto da un registro. Gira nel processo separato, su un thread STA.</summary>
public static class JobHost
{
    public static void Run(string file, bool silent = false)
    {
        if (JobLog.Load(file) is not { End: null } log) return;
        JobEnd end;
        try
        {
            if (log.Job.Kind != JobKind.Undo) end = FileOperations.Run(log.Job, log.Add, silent);
            else if (JobLog.Load(log.Job.UndoOf!) is not { } original) end = new(true, T("Non trovo più il registro di quell'operazione.", "The record of that operation can no longer be found."));
            else if (original.PlanUndo(out var why) is { Count: > 0 } moves)
            {
                end = FileOperations.Undo(moves, log.Add, silent);
                if (log.Done.Any()) File.Delete(original.File); // annullata una volta, non si ripropone
            }
            else end = new(true, why);
        }
        catch (Exception e) { end = new(true, FileOperations.Explain(e.HResult)); }
        log.Finish(end);
    }
}

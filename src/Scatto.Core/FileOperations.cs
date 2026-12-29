using System.Runtime.InteropServices;

namespace Scatto.Core;

/// <summary>Le operazioni sui file, tutte affidate a Windows: qui non si copia, sposta o cancella nulla direttamente.</summary>
public static class FileOperations
{
    internal enum Act { Copy, Move, Rename, New, Delete }

    /// <param name="Item">L'elemento già aperto, per quelli presi dal cestino.</param>
    internal sealed record Action(Act Act, string Source, string Folder, string? Name = null, IShellItem? Item = null);

    const uint RenameOnCollision = 0x8, AlreadyConfirmed = 0x10, AllowUndo = 0x40, NoConfirmNewFolder = 0x200, WarnIfPermanent = 0x4000, RecycleOnDelete = 0x80000;
    const uint Silent = 0x4 | 0x10 | 0x400; // nessuna finestra e nessuna domanda: solo per i test

    /// <summary>Va chiamata da un thread STA. Domande, avanzamento ed errori li mostra Windows.</summary>
    public static JobEnd Run(FileJob job, Action<JobStep> step, bool silent = false)
    {
        var target = job.Target;
        if (target is not null && !Directory.Exists(target)) return new(true, T($"La cartella «{NameOf(target)}» non esiste più.", $"The folder “{NameOf(target)}” no longer exists."));
        // Windows non deve chiedere: o l'elemento va nel cestino, da cui si torna indietro, o mustRecycle lo lascia dov'è.
        var flags = job.Kind == JobKind.Recycle ? AllowUndo | RecycleOnDelete | AlreadyConfirmed
            : job is { Kind: JobKind.Delete, PermanentOk: true } ? AlreadyConfirmed : 0;
        var actions = new List<Action>();
        switch (job.Kind)
        {
            case JobKind.Copy or JobKind.Move:
                if (job.Sources.Any(s => Directory.Exists(s) && CloudFolders.IsInside(target!, [s]) && !(job.Kind == JobKind.Move && IsIn(s, target!))))
                    return new(true, T("Una cartella non può andare dentro se stessa.", "A folder cannot go inside itself."));
                // Copiare dove si è già crea un duplicato; spostare dove si è già non fa nulla.
                if (job.Kind == JobKind.Copy && job.Sources.Any(s => IsIn(s, target!))) flags |= RenameOnCollision;
                actions.AddRange(job.Sources.Where(s => job.Kind == JobKind.Copy || !IsIn(s, target!))
                    .Select(s => new Action(job.Kind == JobKind.Copy ? Act.Copy : Act.Move, s, target!)));
                break;
            case JobKind.Rename:
                actions.Add(new(Act.Rename, job.Sources[0], Path.GetDirectoryName(job.Sources[0])!, job.Name));
                break;
            case JobKind.NewFolder or JobKind.NewFile:
                actions.Add(new(Act.New, target!, target!, job.Name));
                break;
            case JobKind.Recycle or JobKind.Delete:
                actions.AddRange(job.Sources.Select(s => new Action(Act.Delete, s, "")));
                break;
            default:
                throw new ArgumentException("Annulla passa da Undo.", nameof(job));
        }
        return Perform(actions, flags, job.Kind == JobKind.NewFolder, step, silent, mustRecycle: job is { Kind: JobKind.Recycle, PermanentOk: false });
    }

    /// <summary>Esegue un annullamento già verificato. In caso di conflitto dell'ultimo istante rinomina, non sovrascrive.</summary>
    internal static JobEnd Undo(IReadOnlyList<UndoMove> moves, Action<JobStep> step, bool silent)
    {
        var inBin = ShellInterop.FindInRecycleBin(moves.Where(m => m.FromBin).Select(m => m.From));
        var actions = moves.Select(m => m.To is null
            ? new Action(Act.Delete, m.From, "")
            : new Action(Act.Move, m.From, Path.GetDirectoryName(m.To)!, Path.GetFileName(m.To), m.FromBin ? inBin[m.From] : null)).ToList();
        return Perform(actions, RenameOnCollision | AllowUndo | RecycleOnDelete | AlreadyConfirmed, newFolder: false, step, silent, mustRecycle: true);
    }

    /// <summary>
    /// Percorsi molto lunghi, dischi di rete e chiavette possono non avere il cestino, e per un solo elemento così Windows
    /// eliminerebbe per sempre l'intero gruppo. Con <paramref name="mustRecycle"/> il gruppo si ferma prima di toccare qualcosa
    /// e si divide a metà, finché resta isolato solo l'elemento che non si può riciclare: quello rimane dov'è.
    /// </summary>
    static JobEnd Perform(List<Action> actions, uint flags, bool newFolder, Action<JobStep> step, bool silent, bool mustRecycle)
    {
        string? firstError = null;
        void NotRecyclable(Action action)
        {
            var error = T($"«{NameOf(action.Source)}» non può andare nel cestino: l'ho lasciato dov'è.", $"“{NameOf(action.Source)}” cannot go to the Recycle Bin: it was left where it is.");
            firstError ??= error;
            step(new(action.Source, null, Error: error, NoBin: true));
        }

        if (mustRecycle)
        {
            if (!silent) flags |= WarnIfPermanent; // se qualcosa sfuggisse ai controlli qui sotto, lo chiede Windows
            var room = new BinRoom();
            var tooBig = actions.Where(a => a.Act == Act.Delete && !room.Fits(a.Source)).ToList();
            tooBig.ForEach(NotRecyclable);
            actions = [.. actions.Except(tooBig)];
        }
        var groups = new Stack<List<Action>>([actions]);
        while (groups.TryPop(out var group))
        {
            if (group.Count == 0) continue;
            var done = new HashSet<Action>(ReferenceEqualityComparer.Instance);
            Action? blocked = null;
            var end = PerformOnce(group, flags, newFolder, silent, mustRecycle, (action, result) =>
            {
                if (ReferenceEquals(blocked, action)) return; // l'esito dell'interruzione chiesta da noi
                done.Add(action);
                step(result);
            }, action => blocked = action);
            if (blocked is null)
            {
                firstError ??= end.Error;
                if (end.Aborted && done.Count < group.Count) return new(true, firstError); // fermata a metà: il resto non si tocca
                continue;
            }
            var rest = group.Where(a => !done.Contains(a)).ToList();
            if (rest.Count == 1)
            {
                NotRecyclable(blocked);
                continue;
            }
            groups.Push(rest[(rest.Count / 2)..]);
            groups.Push(rest[..(rest.Count / 2)]);
        }
        return new(firstError is not null, firstError);
    }

    static JobEnd PerformOnce(List<Action> actions, uint flags, bool newFolder, bool silent, bool mustRecycle, Action<Action, JobStep> step, Action<Action> block)
    {
        var operation = (IFileOperation)new FileOperationObject();
        try
        {
            operation.SetOperationFlags(flags | NoConfirmNewFolder | (silent ? Silent : 0));
            string? firstError = null;
            void Report(Action action, JobStep done)
            {
                firstError ??= done.Error;
                step(action, done);
            }

            var folders = new Dictionary<string, IShellItem>(StringComparer.OrdinalIgnoreCase);
            IShellItem Folder(string path) => folders.TryGetValue(path, out var known) ? known : folders[path] = ShellInterop.Item(path);
            var sinks = new List<Sink>();
            var missed = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var action in actions)
            {
                try
                {
                    var sink = new Sink(action, done => Report(action, done), missed, mustRecycle ? () => block(action) : null);
                    switch (action.Act)
                    {
                        case Act.New: operation.NewItem(Folder(action.Folder), (uint)(newFolder ? FileAttributes.Directory : FileAttributes.Normal), action.Name!, null, sink); break;
                        case Act.Copy: operation.CopyItem(ShellInterop.Item(action.Source), Folder(action.Folder), action.Name, sink); break;
                        case Act.Move: operation.MoveItem(action.Item ?? ShellInterop.Item(action.Source), Folder(action.Folder), action.Name, sink); break;
                        case Act.Rename: operation.RenameItem(ShellInterop.Item(action.Source), action.Name!, sink); break;
                        case Act.Delete: operation.DeleteItem(ShellInterop.Item(action.Source), sink); break;
                    }
                    sinks.Add(sink);
                }
                catch (Exception e) when (e is COMException or IOException or UnauthorizedAccessException or ArgumentException)
                {
                    Report(action, new(action.Source, null, Error: Explain(e.HResult))); // per esempio sparito nel frattempo: gli altri proseguono
                }
            }
            if (sinks.Count == 0) return new(true, firstError);
            var result = operation.PerformOperations();
            sinks.ForEach(s => s.Finish());
            operation.GetAnyOperationsAborted(out var aborted);
            if (missed.Count > 0) firstError ??= Missed(missed.Count, actions[0].Act);
            if (result < 0) firstError ??= Explain(result);
            if (aborted) firstError ??= Explain(UserCancelled); // per esempio a metà di una cartella, che risulta già creata
            return new(aborted || firstError is not null, firstError);
        }
        finally { Marshal.FinalReleaseComObject(operation); }
    }

    static string Missed(int count, Act act)
    {
        var (one, many) = act switch { Act.Copy => ("copiato", "copiati"), Act.Delete => ("eliminato", "eliminati"), _ => ("spostato", "spostati") };
        var done = act switch { Act.Copy => "copied", Act.Delete => "deleted", _ => "moved" };
        return count == 1 ? T($"1 elemento non è stato {one}: è ancora nella cartella di partenza.", $"1 item was not {done}: it is still in its original folder.")
            : T($"{Number(count)} elementi non sono stati {many}: sono ancora nella cartella di partenza.", $"{Number(count)} items were not {done}: they are still in their original folder.");
    }

    static bool IsIn(string path, string folder) =>
        string.Equals(Path.GetDirectoryName(Path.TrimEndingDirectorySeparator(path))?.TrimEnd('\\'), folder.TrimEnd('\\'), StringComparison.OrdinalIgnoreCase);

    internal static string NameOf(string path) => Path.GetFileName(Path.TrimEndingDirectorySeparator(path)) is { Length: > 0 } name ? name : path;

    static bool Exists(string path) => File.Exists(path) || Directory.Exists(path);

    const int UserCancelled = unchecked((int)0x800704C7);

    /// <summary>I casi comuni in parole semplici; per gli altri resta il codice, utile per cercare aiuto.</summary>
    internal static string Explain(int code) => unchecked((uint)code) switch
    {
        0x80270000 or 0x80270001 or 0x800704C7 => T("Hai interrotto l'operazione.", "You stopped the operation."),
        0x80270027 or 0x80270028 or 0x80070020 => T("Un file è in uso: chiudi il programma che lo sta usando e riprova.", "A file is in use: close the program using it and try again."),
        0x80270002 or 0x80270021 or 0x80270022 or 0x80070005 => T("Non hai il permesso di modificare questo elemento.", "You do not have permission to change this item."),
        0x80270023 or 0x80270024 or 0x80070002 or 0x80070003 => T("L'elemento non esiste più.", "The item no longer exists."),
        0x80070070 or 0x80270033 => T("Non c'è abbastanza spazio sul disco.", "There is not enough space on the disk."),
        (uint)ShellInterop.AmbiguousName => T("Il nome, o quello di una cartella che lo contiene, finisce con uno spazio o con un punto: Windows lo confonderebbe con un altro, quindi non lo tocco.", "The name, or the name of a folder containing it, ends with a space or a dot: Windows would confuse it with another one, so it was left alone."),
        0x8007007B => T("Questo nome non è valido.", "This name is not valid."),
        0x80070013 => T("Il disco è protetto da scrittura.", "The disk is write-protected."),
        var other => T($"Windows non ha completato l'operazione (codice {other:X8}).", $"Windows did not complete the operation (code {other:X8})."),
    };

    /// <summary>Riceve da Windows l'esito di un solo elemento. Di quelli dentro una cartella interessa solo se mancano.</summary>
    /// <param name="missed">Ciò che dentro una cartella non è riuscito: Windows dà la cartella comunque per fatta.</param>
    internal sealed class Sink(Action action, Action<JobStep> report, HashSet<string> missed, System.Action? notRecyclable) : IFileOperationProgressSink
    {
        bool existed;
        JobStep? failed;

        /// <summary>Un elemento non riuscito si dice solo alla fine: dopo "Sostituisci" o "Riprova" Windows ne dà un secondo esito.</summary>
        public void Finish() { if (failed is not null) report(failed); }

        string Wanted => Path.Combine(action.Folder, string.IsNullOrEmpty(action.Name) ? NameOf(action.Source) : action.Name);

        void Before(uint flags)
        {
            // Windows non dice se ha unito o sostituito qualcosa: lo si guarda un attimo prima.
            if (IsMain(flags)) existed = Exists(Wanted) && !string.Equals(Wanted, action.Source, StringComparison.OrdinalIgnoreCase);
        }

        void After(uint flags, IShellItem? item, int result, IShellItem? created)
        {
            const int skipped = 0x00270005;
            if (!IsMain(flags))
            {
                if (result < 0 || result == skipped) missed.Add(ShellInterop.PathOf(item!));
                else if (missed.Count > 0) missed.Remove(ShellInterop.PathOf(item!)); // riuscito dopo "Riprova"
                return;
            }
            failed = null;
            if (result < 0) { failed = new(action.Source, null, Error: Explain(result)); return; }
            if (created is null)
            {
                if (action.Act == Act.Delete && result != skipped) report(new(action.Source, null));
                else failed = new(action.Source, null, Error: T("Un elemento è stato saltato.", "An item was skipped."));
                return;
            }
            var path = ShellInterop.PathOf(created);
            if (action.Act != Act.Delete) path = Path.Combine(action.Folder, Path.GetFileName(path)); // Windows abbrevia le cartelle dei percorsi lunghi
            report(new(action.Act == Act.New ? path : action.Source, path, existed && string.Equals(path, Wanted, StringComparison.OrdinalIgnoreCase)));
        }

        static bool IsMain(uint flags) => (flags & 0x1000) == 0;

        public void PreRenameItem(uint flags, IShellItem item, string name) => Before(flags);
        public void PostRenameItem(uint flags, IShellItem item, string name, int result, IShellItem? created) => After(flags, item, result, created);
        public void PreMoveItem(uint flags, IShellItem item, IShellItem folder, string name) => Before(flags);
        public void PostMoveItem(uint flags, IShellItem item, IShellItem folder, string name, int result, IShellItem? created) => After(flags, item, result, created);
        public void PreCopyItem(uint flags, IShellItem item, IShellItem folder, string name) => Before(flags);
        public void PostCopyItem(uint flags, IShellItem item, IShellItem folder, string name, int result, IShellItem? created) => After(flags, item, result, created);
        public int PreDeleteItem(uint flags, IShellItem item)
        {
            const uint willRecycle = 0x80;
            const int abort = unchecked((int)0x80004004);
            if (notRecyclable is null || (flags & willRecycle) != 0) return 0;
            notRecyclable();
            return abort;
        }

        public void PostDeleteItem(uint flags, IShellItem item, int result, IShellItem? created) => After(flags, item, result, created);
        public void PreNewItem(uint flags, IShellItem folder, string name) { }
        public void PostNewItem(uint flags, IShellItem folder, string name, string template, uint attributes, int result, IShellItem? created) => After(flags, null, result, created);
        public void StartOperations() { }
        public void FinishOperations(int result) { }
        public void UpdateProgress(uint total, uint done) { }
        public void ResetTimer() { }
        public void PauseTimer() { }
        public void ResumeTimer() { }
    }
}

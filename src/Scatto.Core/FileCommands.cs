namespace Scatto.Core;

/// <summary>Le domande all'utente, che i comandi fanno senza conoscere le finestre.</summary>
/// <param name="AskName">Titolo, nome proposto, controllo mentre si scrive. Null se l'utente rinuncia.</param>
/// <param name="Confirm">Titolo, spiegazione, testo del pulsante che procede.</param>
/// <param name="PickFolder">Titolo e cartella di partenza. Null se l'utente rinuncia.</param>
public sealed record Dialogs(
    Func<string, string, Func<string, NameCheck>, string?> AskName,
    Func<string, string, string, bool> Confirm,
    Func<string, string, string?> PickFolder);

/// <summary>I comandi sui file: chiedono ciò che serve, avviano l'operazione e aggiornano i pannelli.</summary>
public sealed class FileCommands(JobRunner runner, Dialogs dialogs, Func<IEnumerable<Pane>> panes, Func<string, IReadOnlyList<string>> cloudRoots)
{
    /// <summary>Un messaggio per l'utente; vero se è un problema.</summary>
    public event Action<string, bool>? Said;

    /// <param name="target">Null se la cartella va chiesta.</param>
    /// <returns>Vero se è andato tutto a buon fine.</returns>
    public async Task<bool> TransferAsync(JobKind kind, IReadOnlyList<string> sources, string? target, string startFolder = "")
    {
        if (kind == JobKind.Move) sources = Outermost(sources);
        if (sources.Count == 0) return false;
        target ??= dialogs.PickFolder(kind == JobKind.Copy ? T("Scegli dove copiare", "Choose where to copy") : T("Scegli dove spostare", "Choose where to move"), startFolder);
        if (target is null) return false;
        var online = await CountOnlineAsync(sources, target, kind);
        if (online.Files > 0 && !dialogs.Confirm(T("Questi file vanno scaricati", "Download needed"),
            T($"{Files(online.Files)} solo su OneDrive ({online.SizeText}), non su questo PC. Per {(kind == JobKind.Copy ? "copiarli" : "spostarli")} qui, Windows li deve prima scaricare.",
                $"{Files(online.Files)} only on OneDrive ({online.SizeText}), not on this PC. To {(kind == JobKind.Copy ? "copy" : "move")} {(online.Files == 1 ? "it" : "them")} here, Windows has to download {(online.Files == 1 ? "it" : "them")} first."),
            T("Scarica e continua", "Download and continue"))) return false;
        return (await RunAsync(new(kind, sources, target))).End is { Aborted: false, Error: null };
    }

    public Task NewFolderAsync(string folder) => CreateAsync(JobKind.NewFolder, folder, T("Nuova cartella", "New folder"), T("Nuova cartella", "New folder"));
    public Task NewFileAsync(string folder) => CreateAsync(JobKind.NewFile, folder, T("Nuovo file di testo", "New text file"), T("Nuovo documento.txt", "New document.txt"));

    async Task CreateAsync(JobKind kind, string folder, string title, string proposal)
    {
        var taken = await Task.Run(() => NamesIn(folder));
        if (dialogs.AskName(title, FileNames.Free(proposal, taken), name => FileNames.Check(name, taken, null)) is { } name)
            await RunAsync(new(kind, [], folder, FileNames.Clean(name)));
    }

    public async Task RenameAsync(string path)
    {
        var current = FileOperations.NameOf(path);
        var (isFolder, taken) = await Task.Run(() => (Directory.Exists(path), NamesIn(Path.GetDirectoryName(path)!)));
        var name = dialogs.AskName(isFolder ? T("Rinomina la cartella", "Rename the folder") : T("Rinomina il file", "Rename the file"), current, text => FileNames.Check(text, taken, current, isFolder));
        if (name is not null && FileNames.Clean(name) is var clean && clean != current) await RunAsync(new(JobKind.Rename, [path], Name: clean));
    }

    /// <summary>Nel cestino, da dove si può tornare indietro. Ciò che non può andarci si elimina solo dopo una domanda.</summary>
    public async Task RecycleAsync(IReadOnlyList<string> sources)
    {
        sources = Outermost(sources);
        if (sources.Count == 0) return;
        // I file solo online non passano dal cestino del PC: vanno in un'operazione a parte, o vi trascinerebbero anche gli altri.
        var (container, onlineOnly, total) = await WithNoticeAsync(() => InTheCloud(sources));
        if (container is not null)
        {
            Said?.Invoke(T($"«{FileOperations.NameOf(container)}» contiene una cartella sincronizzata, come OneDrive: per sicurezza non ho eliminato nulla. Aprila ed elimina solo ciò che non ti serve.",
                $"“{FileOperations.NameOf(container)}” contains a synced folder, such as OneDrive: to be safe, nothing was deleted. Open it and delete only what you do not need."), true);
            return;
        }
        if (onlineOnly.Count > 0 && !dialogs.Confirm(T("Eliminare da tutti i dispositivi?", "Delete from all your devices?"),
            T($"{Files(total.Files)} solo su OneDrive, non su questo PC. {(total.All > total.Files ? $"Con tutto ciò che hai selezionato lì, elimini {Number(total.All)} file in tutto. " : "")}" +
                "Spariscono da tutti i tuoi dispositivi, possono non passare dal cestino di questo PC e «Annulla» non può riportarli indietro. " +
                "Se cambi idea, per circa 30 giorni li trovi nel cestino di OneDrive sul sito web.",
                $"{Files(total.Files)} only on OneDrive, not on this PC. {(total.All > total.Files ? $"With everything you selected there, you are deleting {Number(total.All)} files in all. " : "")}" +
                "Anything you delete here disappears from all your devices, may skip this PC's Recycle Bin, and “Undo” cannot bring it back. " +
                "If you change your mind, you can find it for about 30 days in the recycle bin on the OneDrive website."), T("Elimina", "Delete"))) return;

        var local = sources.Except(onlineOnly).ToArray();
        if (local.Length > 0)
        {
            var log = await RunAsync(new(JobKind.Recycle, local));
            var noBin = log.Steps.Where(s => s.NoBin).Select(s => s.Source).ToArray();
            if (noBin.Length > 0 && dialogs.Confirm(T("Non può andare nel cestino", "It cannot go to the Recycle Bin"),
                T($"Il cestino non accetta {(noBin.Length == 1 ? Quoted(FileOperations.NameOf(noBin[0])) : $"{Number(noBin.Length)} elementi")}: succede sulle chiavette, in rete, con percorsi molto lunghi o quando non c'è abbastanza spazio nel cestino. " +
                    "Se procedi, l'eliminazione è definitiva: non si potrà annullare.",
                    $"The Recycle Bin does not accept {(noBin.Length == 1 ? Quoted(FileOperations.NameOf(noBin[0])) : $"{Number(noBin.Length)} items")}. This happens with USB drives, network locations, very long paths, or when the Recycle Bin does not have enough space. " +
                    "If you continue, the deletion is permanent and cannot be undone."), T("Elimina per sempre", "Delete permanently")))
                await RunAsync(new(JobKind.Delete, noBin, PermanentOk: true));
        }
        if (onlineOnly.Count > 0) await RunAsync(new(JobKind.Recycle, onlineOnly, PermanentOk: true));
    }

    /// <summary>Senza cestino. La conferma la chiede Windows.</summary>
    public async Task DeleteAsync(IReadOnlyList<string> sources)
    {
        if (sources.Count > 0) await RunAsync(new(JobKind.Delete, Outermost(sources)));
    }

    public async Task UndoAsync()
    {
        if (runner.Last is not { } last)
        {
            Said?.Invoke(T("Non c'è nulla da annullare.", "There is nothing to undo."), false);
            return;
        }
        foreach (var pane in panes()) pane.Release([.. last.Done.Select(s => s.Result).OfType<string>()]);
        var selections = Selections();
        if (await runner.UndoAsync() is not { } log) return;
        await ShowAsync(log, selections, runner.Last == last ? T(" Se puoi rimediare, premi di nuovo «Annulla»; se no, premendolo la salto.", " Fix the problem and press “Undo” again. If you cannot fix it, pressing “Undo” skips this operation.")
            : !log.Done.Any() && runner.Last is not null ? T(" Il prossimo «Annulla» riguarda l'operazione precedente.", " The next “Undo” applies to the operation before this one.") : "");
    }

    async Task<JobLog> RunAsync(FileJob job)
    {
        if (job.Kind is JobKind.Move or JobKind.Rename or JobKind.Recycle or JobKind.Delete)
            foreach (var pane in panes()) pane.Release(job.Sources);
        var selections = Selections(job.Kind is JobKind.Move or JobKind.Recycle or JobKind.Delete ? job.Sources : null);
        var log = await runner.RunAsync(job);
        await ShowAsync(log, selections, runner.Last == log && log.CanUndo(out _) ? T(" Hai cambiato idea? Premi «Annulla».", " Changed your mind? Press “Undo”.") : "");
        return log;
    }

    Dictionary<Pane, (IReadOnlyList<string> Selected, string? Next)> Selections(IReadOnlyList<string>? leaving = null) =>
        panes().ToDictionary(p => p, p => (p.SelectedPaths, leaving is null ? null : p.After(leaving)));

    async Task ShowAsync(JobLog log, Dictionary<Pane, (IReadOnlyList<string> Selected, string? Next)> selections, string advice)
    {
        Said?.Invoke(log.Describe() + advice, log.End is { Error: not null });
        await Task.WhenAll(panes().Select(p => selections.GetValueOrDefault(p, ([], null)) is var (selected, next) ? p.ShowOutcomeAsync(log, selected, next) : Task.CompletedTask));
    }

    /// <summary>Senza ciò che sta già dentro una cartella dell'elenco, tipico dei risultati di ricerca: segue la sua cartella.</summary>
    static IReadOnlyList<string> Outermost(IReadOnlyList<string> sources)
    {
        var all = sources.Select(Path.TrimEndingDirectorySeparator).ToHashSet(StringComparer.OrdinalIgnoreCase);
        return [.. all.Where(source =>
        {
            for (var parent = Path.GetDirectoryName(source); parent is not null; parent = Path.GetDirectoryName(parent))
                if (all.Contains(parent)) return false;
            return true;
        })];
    }

    static string[] NamesIn(string folder)
    {
        try { return [.. Directory.EnumerateFileSystemEntries(folder).Select(p => Path.GetFileName(p))]; }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return []; } // se serve, lo dirà Windows
    }

    static string Files(int count) => count == 1 ? T("Un file è", "One file is") : T($"{Number(count)} file sono", $"{Number(count)} files are");

    /// <summary>Quanti file si scaricherebbero. Spostare dentro la stessa cartella cloud non scarica nulla.</summary>
    Task<OnlineOnly> CountOnlineAsync(IReadOnlyList<string> sources, string target, JobKind kind) => WithNoticeAsync(() =>
    {
        var roots = cloudRoots(target);
        var leaving = sources.Where(s => kind == JobKind.Copy || !roots.Any(r => CloudFolders.IsInside(s, [r]) && CloudFolders.IsInside(target, [r]))).ToArray();
        return leaving.Length == 0 ? new(0, 0, 0) : OnlineOnly.Count(leaving, cloudRoots(leaving[0]), default);
    });

    /// <summary>Tra gli elementi da eliminare: uno che contiene un'intera cartella cloud, se c'è, e quelli con file solo online.</summary>
    (string? Container, IReadOnlyList<string> OnlineOnly, OnlineOnly Total) InTheCloud(IReadOnlyList<string> sources)
    {
        var roots = cloudRoots(Path.GetDirectoryName(sources[0]) ?? sources[0]); // una volta sola: costa decine di millisecondi
        var (found, total) = (new List<string>(), new OnlineOnly(0, 0, 0));
        foreach (var source in sources)
        {
            if (roots.Any(r => CloudFolders.IsInside(r, [source]))) return (source, [], total);
            if (!CloudFolders.IsInside(source, roots) || OnlineOnly.Count([source], roots, default) is not { Files: > 0 } count) continue;
            found.Add(source);
            total = new(total.Files + count.Files, total.Bytes + count.Bytes, total.All + count.All);
        }
        return (null, found, total);
    }

    async Task<TResult> WithNoticeAsync<TResult>(Func<TResult> check)
    {
        var checking = Task.Run(check);
        if (await Task.WhenAny(checking, Task.Delay(400)) != checking) Said?.Invoke(T("Controllo quali file sono solo su OneDrive…", "Checking which files are only on OneDrive…"), false);
        return await checking;
    }
}

namespace Scatto.Core;

/// <param name="Order">Letto a ogni aggiornamento: può cambiare durante la ricerca.</param>
public sealed record ContentRequest(string Text, string ActiveFolder, bool Everywhere, bool IncludeAll, Func<(SortColumn Column, bool Descending)> Order);

/// <param name="Coverage">Che cosa è stato cercato e che cosa no.</param>
/// <param name="CanIncludeAll">Vero se ripetere con "Includi tutto" può trovare altro.</param>
/// <param name="Problem">Un motore che non ha funzionato, oppure null.</param>
public sealed record ContentUpdate(IReadOnlyList<Entry> Items, string Coverage, bool CanIncludeAll, string? Problem, bool Final);

/// <summary>Cerca nel contenuto con due motori insieme. Gli aggiornamenti arrivano sempre nel contesto di chi chiama.</summary>
/// <param name="cloudRoots">Le cartelle cloud conosciute, compresa quella data se è sincronizzata.</param>
public sealed class ContentSearch(IndexQuery index, ScanText scan, Func<string, IReadOnlyList<string>> cloudRoots)
{
    /// <summary>Nella cartella attiva l'indice serve solo per questi: gli altri li legge già rg.exe, che salta quelli ignorati.</summary>
    static readonly HashSet<string> Documents = new(StringComparer.OrdinalIgnoreCase)
    {
        ".pdf", ".doc", ".docx", ".docm", ".dot", ".dotx", ".xls", ".xlsx", ".xlsm", ".xlsb", ".ppt", ".pptx", ".pptm",
        ".odt", ".ods", ".odp", ".rtf", ".msg", ".eml", ".one", ".epub", ".zip",
    };

    public async Task RunAsync(ContentRequest request, IProgress<ContentUpdate> progress, CancellationToken ct)
    {
        var terms = ContentQuery.Parse(request.Text);
        if (terms.Count == 0)
        {
            progress.Report(new([], "", false, null, true));
            return;
        }
        progress.Report(new([], T("Cerco nel contenuto…", "Searching file contents…"), false, null, false));

        string? folder = null;
        IReadOnlyList<string> roots = [];
        if (!request.Everywhere)
        {
            folder = await Task.Run(() => CloudFolders.RealPath(request.ActiveFolder), ct);
            roots = await Task.Run(() => cloudRoots(folder), ct);
        }
        var readsText = folder is not null && !CloudFolders.IsInside(folder, roots);

        var found = new Dictionary<string, Entry>(StringComparer.OrdinalIgnoreCase);
        var indexing = Task.Run(async () =>
        {
            var result = await index(terms, folder, ct);
            foreach (var file in result.Paths)
            {
                ct.ThrowIfCancellationRequested();
                if (!readsText || request.IncludeAll || Documents.Contains(Path.GetExtension(file)) || CloudFolders.IsInside(file, roots)) Add(file);
            }
            return result;
        }, ct);
        var scanning = readsText ? Task.Run(() => scan(new(terms, folder!, roots, request.IncludeAll), Add, ct), ct) : null;
        Task work = scanning is null ? indexing : Task.WhenAll(indexing, scanning);

        var reported = 0;
        while (await Task.WhenAny(work, Task.Delay(250, ct)) != work)
        {
            ct.ThrowIfCancellationRequested();
            if (Count() == reported) continue;
            var partial = await SortedAsync();
            ct.ThrowIfCancellationRequested();
            reported = partial.Length;
            progress.Report(new(partial, T("Cerco nel contenuto…", "Searching file contents…"), false, null, false));
        }
        await work;
        var items = await SortedAsync();
        ct.ThrowIfCancellationRequested();
        progress.Report(Describe(items, await indexing, scanning is null ? null : await scanning));

        void Add(string file)
        {
            if (FolderReader.FromPath(file) is { } entry) lock (found) found.TryAdd(file, entry);
        }

        int Count() { lock (found) return found.Count; }

        async Task<Entry[]> SortedAsync()
        {
            while (true)
            {
                var (column, descending) = request.Order();
                var sorted = await Task.Run(() =>
                {
                    Entry[] all;
                    lock (found) all = [.. found.Values];
                    return all.Order(EntryOrder.By(column, descending)).ToArray();
                }, ct);
                if ((column, descending) == request.Order()) return sorted;
            }
        }

        ContentUpdate Describe(Entry[] results, IndexResult fromIndex, ScanOutcome? fromScan)
        {
            var scanned = fromScan is not null and not ScanOutcome.NotStarted;
            var indexed = fromIndex.Status == IndexStatus.Ok;
            var canIncludeAll = scanned && !request.IncludeAll;
            var text = new List<string>();
            if (scanned)
            {
                text.Add((request.IncludeAll ? T("Cercato in tutti i file della cartella", "Searched all the files in the folder") : T("Cercato nei file di testo", "Searched text files")) + (indexed ? T(" e nei documenti indicizzati.", " and indexed documents.") : "."));
                if (canIncludeAll) text.Add(T("Esclusi: binari, nascosti e ignorati da git.", "Excluded: binary files, hidden files and files ignored by git."));
                if (roots.Any(root => CloudFolders.IsInside(root, [folder!])))
                    text.Add(indexed ? T("Nelle sottocartelle cloud ho usato solo l'indice: i file solo online non sono cercati.", "In cloud subfolders only the index was used: online-only files are not searched.") : T("Le sottocartelle cloud non sono state cercate.", "Cloud subfolders were not searched."));
            }
            else if (fromIndex.Status == IndexStatus.Unavailable || fromScan is not null && fromIndex.Status == IndexStatus.OnlySymbols)
                text.Add(T("Non ho potuto cercare.", "The search could not be done."));
            else if (fromIndex.Status == IndexStatus.OnlySymbols)
                text.Add(T("Non ho cercato: l'indice di Windows non cerca simboli. Per i file di testo apri la cartella e scegli «Questa cartella».", "Nothing was searched: the Windows index does not look for symbols. For text files, open the folder and choose “This folder”."));
            else if (fromScan is not null)
                text.Add(T("Cercato solo nei documenti indicizzati da Windows.", "Searched only the documents indexed by Windows."));
            else if (folder is not null)
                text.Add(T("Cartella cloud: cercato solo nei documenti indicizzati da Windows. I file solo online non sono cercati.", "Cloud folder: searched only the documents indexed by Windows. Online-only files are not searched."));
            else
                text.Add(T("Cercato nei documenti indicizzati da Windows. Non cercati: posizioni non indicizzate, file solo online e gran parte di codice e note. Per quelli apri la cartella e scegli «Questa cartella».",
                    "Searched the documents indexed by Windows. Not searched: places that are not indexed, online-only files and most code and notes. For those, open the folder and choose “This folder”."));

            if (fromIndex.Status == IndexStatus.NothingIndexed) text.Add(T("Windows non ha documenti indicizzati qui: PDF e file Office non sono cercati.", "Windows has no indexed documents here: PDF and Office files are not searched."));
            if (scanned && fromIndex.Status == IndexStatus.OnlySymbols) text.Add(T("L'indice di Windows non cerca simboli: PDF e file Office non sono cercati.", "The Windows index does not look for symbols: PDF and Office files are not searched."));
            if (fromIndex.Truncated) text.Add(T("Dall'indice ho preso solo i primi 5.000 file.", $"Only the first {Number(5000)} files were taken from the index."));
            if (fromScan == ScanOutcome.LimitReached) text.Add(T("Mi sono fermato a 100.000 file.", $"The search stopped at {Number(100_000)} files."));
            if (fromScan == ScanOutcome.SomeUnreadable) text.Add(T("Alcuni file non sono leggibili e sono stati saltati.", "Some files could not be read and were skipped."));

            var problem = fromIndex.Status == IndexStatus.Unavailable ? T("L'indice di Windows non risponde: PDF e file Office non sono cercati.", "The Windows index is not responding: PDF and Office files are not searched.")
                : fromScan == ScanOutcome.NotStarted ? T("rg.exe non si avvia o si è interrotto: ho cercato solo nei documenti indicizzati.", "rg.exe did not start, or it stopped unexpectedly: only the indexed documents were searched.") : null;
            return new(results, string.Join(' ', text), canIncludeAll, problem, true);
        }
    }
}

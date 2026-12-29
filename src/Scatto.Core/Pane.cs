using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.CompilerServices;

namespace Scatto.Core;

public delegate Task<IReadOnlyList<Entry>> ReadFolder(string path, bool showHidden, CancellationToken ct);

/// <param name="IncludeAll">Solo nel contenuto: anche i file nascosti, binari e ignorati da git.</param>
public sealed record ActiveSearch(string Text, bool Everywhere, bool Content = false, bool IncludeAll = false);

/// <summary>Lo stato di un pannello. Va usato da un solo thread; il disco si legge sempre altrove.</summary>
public sealed partial class Pane(NameSearch search, Func<bool> showHidden, ReadFolder? read = null, ContentSearch? content = null, WeighFolders? weigh = null) : INotifyPropertyChanged, IDisposable
{
    readonly ReadFolder read = read ?? FolderReader.ReadAsync;
    readonly List<string> back = [], forward = [];
    CancellationTokenSource? cancel;
    int currentRun;
    IReadOnlyList<Entry> folderItems = [];
    IReadOnlyList<string> selectionBeforeSearch = [];
    SearchSource lastSource;
    readonly SynchronizationContext? context = SynchronizationContext.Current;
    FolderWatcher? watcher;
    string watchedFolder = "";
    bool changedMeanwhile, disposed;
    string? loadingFolder;   // cartella in lettura adesso
    string? postponedFolder; // apertura interrotta da una ricerca: si riprende alla sua fine
    int resultsRun = -1;
    bool contentUnfinished;
    IReadOnlyDictionary<string, long>? weights; // il peso delle sottocartelle di Folder, per nome
    CancellationTokenSource? weighing;          // il calcolo in corso: ha vita propria, un aggiornamento automatico non lo interrompe
    bool weighed;
    (SortColumn Sort, bool Descending)? orderBefore; // l'ordine dell'utente, mentre vale quello di FindLargestAsync

    public event PropertyChangedEventHandler? PropertyChanged;

    public string Folder { get; private set => Set(ref field, value); } = "";
    public IReadOnlyList<Entry> Items { get; private set => Set(ref field, value); } = [];
    public int Total { get; private set => Set(ref field, value); }
    public string? Notice { get; private set => Set(ref field, value); }
    public bool IsBusy { get; private set => Set(ref field, value); }
    public bool IsSearching { get; private set => Set(ref field, value); }
    public IReadOnlyList<string> SelectedPaths { get; set => Set(ref field, value); } = [];
    public SortColumn Sort { get; private set => Set(ref field, value); }
    public bool Descending { get; private set => Set(ref field, value); }
    /// <summary>Il testo della ricerca in corso, vuoto se il pannello mostra una cartella.</summary>
    public string SearchText => Search?.Text ?? "";
    /// <summary>La ricerca in corso o mostrata, null se il pannello mostra una cartella.</summary>
    public ActiveSearch? Search { get; private set => Set(ref field, value); }
    /// <summary>Che cosa ha cercato la ricerca nel contenuto e che cosa no; null in ogni altro caso.</summary>
    public string? Coverage { get; private set => Set(ref field, value); }
    public bool CanIncludeAll { get; private set => Set(ref field, value); }
    /// <summary>Vero se i risultati mostrati rispondono già all'ultimo testo cercato.</summary>
    public bool HasCurrentResults => IsSearching && resultsRun == currentRun;

    /// <summary>Un pannello non mostrato non osserva la cartella: l'osservatore impedirebbe di rinominare quelle superiori.</summary>
    public bool IsShown
    {
        get;
        set
        {
            if (field == value) return;
            field = value;
            if (!value)
            {
                StopWatching();
                StopComparing();
            }
            else if (Folder.Length > 0)
            {
                _ = WatchAsync(Folder);
                changedMeanwhile = true;
                UpdateIfChanged();
            }
        }
    } = true;

    public bool CanGoBack => back.Count > 0;
    public bool CanGoForward => forward.Count > 0;

    /// <summary>Un percorso scritto dall'utente: può avere virgolette e variabili, o indicare un file.</summary>
    public async Task<bool> OpenTypedAsync(string text)
    {
        var path = Environment.ExpandEnvironmentVariables(text.Trim().Trim('"'));
        if (path.Length == 2 && path[1] == ':') path += '\\';
        if (Path.IsPathFullyQualified(path)) return await OpenAsync(Path.GetFullPath(path));
        Notice = T(@"Scrivi un percorso completo, per esempio C:\Documenti.", @"Type a full path, for example C:\Documents.");
        return false;
    }

    /// <summary>Falso se la cartella non si è aperta, anche perché nel frattempo è stato chiesto altro.</summary>
    public async Task<bool> OpenAsync(string folder, string? select = null)
    {
        if (folder.Length == 2 && folder[1] == ':') folder += '\\'; // Everything scrive così i dischi
        folder = Path.TrimEndingDirectorySeparator(folder);
        var previous = Folder;
        if (folder == previous) WeighAgain();
        return await LoadAsync(folder, select is null ? null : [select], () =>
        {
            if (previous.Length == 0 || previous == folder) return;
            back.Add(previous);
            forward.Clear();
        });
    }

    /// <summary>Riapre una cartella salvata; se non c'è più, la più vicina che esiste.</summary>
    public Task RestoreAsync(string folder) => LoadAsync(folder, null, null, openSurvivor: true);

    public Task BackAsync() => MoveAsync(back, forward);
    public Task ForwardAsync() => MoveAsync(forward, back);

    public async Task UpAsync()
    {
        if (Path.GetDirectoryName(Folder) is { Length: > 0 } parent) await OpenAsync(parent, Folder);
    }

    public async Task RefreshAsync()
    {
        if (Search is { } search) await RunAsync(search);
        else if (Folder.Length > 0)
        {
            WeighAgain();
            await LoadAsync(Folder, null, null);
        }
        else if (postponedFolder is { } postponed) await RestoreAsync(postponed);
    }

    public async Task SortByAsync(SortColumn column)
    {
        orderBefore = null; // da qui l'ordine è una scelta dell'utente
        Descending = column == Sort && !Descending;
        Sort = column;
        if (Search is { Content: false } && (IsBusy || lastSource == SearchSource.Everything))
        {
            await RefreshAsync(); // l'elenco può essere parziale: l'ordine giusto lo conosce solo Everything
            return;
        }
        // Non passa da Begin: una cartella in lettura non va interrotta, e userà da sola il nuovo ordine.
        var (searching, shown) = (IsSearching, IsSearching ? Items : folderItems);
        var sorted = await SortedAsync(shown, CancellationToken.None);
        if (searching != IsSearching || !ReferenceEquals(shown, searching ? Items : folderItems) || Sort != column) return;
        if (searching)
        {
            Show(sorted, sorted.Count, SelectedPaths);
            return;
        }
        folderItems = sorted;
        ShowFolder(SelectedPaths);
    }

    public Task SearchAsync(string text, bool everywhere) => RunAsync(new(text, everywhere));

    /// <summary>I file oltre 100 MB. "o" sono quelli solo online: hanno una dimensione, ma non occupano il disco.</summary>
    public const string LargestFiles = "file: size:>100mb !attrib:o";

    public Task FindLargestAsync()
    {
        orderBefore ??= (Sort, Descending);
        (Sort, Descending) = (SortColumn.Size, true);
        return RunAsync(new(LargestFiles, true));
    }

    public Task SearchContentAsync(string text, bool everywhere, bool includeAll = false) => RunAsync(new(text, everywhere, true, includeAll));

    /// <summary>Ripete la ricerca nel contenuto anche nei file nascosti, binari e ignorati da git.</summary>
    public Task IncludeAllAsync() => CanIncludeAll && Search is { } search ? RunAsync(search with { IncludeAll = true }) : Task.CompletedTask;

    async Task RunAsync(ActiveSearch request)
    {
        if (string.IsNullOrWhiteSpace(request.Text))
        {
            await EndSearchAsync();
            return;
        }
        StopWeighing();
        if (Search is null) selectionBeforeSearch = SelectedPaths;
        if (request.Content || !request.Text.Contains("size:", StringComparison.OrdinalIgnoreCase)) RestoreOrder(); // chi ritocca la soglia tiene l'ordine
        Search = request;
        if (loadingFolder is not null && loadingFolder != Folder) postponedFolder = loadingFolder;
        var (run, ct) = Begin();
        var activeFolder = Folder.Length > 0 ? Folder : postponedFolder ?? "";
        try
        {
            await (request.Content ? FindInContentAsync(request, activeFolder, run, ct) : FindNamesAsync(request, activeFolder, run, ct));
        }
        catch (OperationCanceledException) { }
        catch (Exception e) when (IsDiskError(e)) { if (run == currentRun) Notice = Explain(e); }
        finally { End(run); }
    }

    Task FindNamesAsync(ActiveSearch request, string activeFolder, int run, CancellationToken ct)
    {
        contentUnfinished = false;
        return search.RunAsync(new(request.Text, activeFolder, request.Everywhere, Sort, Descending), new Report<SearchUpdate>(update =>
        {
            if (run != currentRun) return;
            resultsRun = run;
            IsSearching = true;
            Coverage = null;
            CanIncludeAll = false;
            lastSource = update.Source;
            Notice = update.Source switch
            {
                SearchSource.FolderScan when request.Text == LargestFiles => T("Everything non risponde: aprilo e riprova per vedere i file più grandi.", "Everything is not responding: open it and try again to see the largest files."),
                SearchSource.FolderScan => T("Everything non risponde: cerco solo in questa cartella.", "Everything is not responding: searching only this folder."),
                SearchSource.UnindexedScan => T("Everything non indicizza questa posizione: la scorro direttamente.", "Everything does not index this place: searching it directly."),
                _ => null,
            };
            shownFolder = null;
            Show(update.Items, update.Total, SelectedPaths);
        }), ct);
    }

    Task FindInContentAsync(ActiveSearch request, string activeFolder, int run, CancellationToken ct)
    {
        if (content is null) throw new InvalidOperationException("Questo pannello non cerca nel contenuto.");
        contentUnfinished = true;
        return content.RunAsync(new(request.Text, activeFolder, request.Everywhere, request.IncludeAll, () => (Sort, Descending)), new Report<ContentUpdate>(update =>
        {
            if (run != currentRun) return;
            resultsRun = run;
            contentUnfinished = !update.Final;
            IsSearching = true;
            Coverage = update.Coverage;
            CanIncludeAll = update.CanIncludeAll;
            Notice = update.Problem;
            shownFolder = null;
            Show(update.Items, update.Items.Count, SelectedPaths);
        }), ct);
    }

    /// <summary>Dai risultati si torna alla cartella.</summary>
    void LeaveResults()
    {
        IsSearching = contentUnfinished = CanIncludeAll = false;
        Coverage = null;
    }

    public async Task EndSearchAsync()
    {
        if (Search is null) return;
        Search = null;
        RestoreOrder();
        if (postponedFolder is { } postponed)
        {
            LeaveResults();
            Notice = null;
            ShowFolder(selectionBeforeSearch);
            if (Folder.Length == 0) await RestoreAsync(postponed);
            else await OpenAsync(postponed);
            return;
        }
        var (run, ct) = Begin();
        try
        {
            var sorted = await SortedAsync(Weighted(folderItems, weights), ct); // l'ordine può essere cambiato durante la ricerca
            if (run != currentRun) return;
            folderItems = sorted;
            LeaveResults();
            Notice = null;
            ShowFolder(selectionBeforeSearch);
        }
        catch (OperationCanceledException) { }
        finally { End(run); }
    }

    /// <summary>Apre una cartella qui o un file con il suo programma. Falso se non è stato possibile.</summary>
    public async Task<bool> ActivateAsync(Entry entry)
    {
        if (entry.IsFolder)
        {
            return await OpenAsync(entry.Path);
        }
        if (!await Task.Run(() => File.Exists(entry.Path)))
        {
            Notice = T("Il file non esiste più.", "The file no longer exists.");
            return false;
        }
        try
        {
            await Task.Run(() => Process.Start(new ProcessStartInfo(entry.Path)
                { UseShellExecute = true, WorkingDirectory = Path.GetDirectoryName(entry.Path) }));
            return true;
        }
        catch (Win32Exception e)
        {
            const int cancelledByUser = 1223;
            if (e.NativeErrorCode != cancelledByUser) Notice = T("Windows non riesce ad aprire questo file.", "Windows cannot open this file.");
            return false;
        }
    }

    /// <summary>Prima di spostare o eliminare: se la cartella mostrata è lì dentro, si smette di osservarla, altrimenti Windows la direbbe in uso.</summary>
    public void Release(IReadOnlyList<string> sources)
    {
        if (!CloudFolders.IsInside(Folder, sources)) return;
        StopWatching();
        StopComparing();
    }

    /// <summary>Mostra subito il risultato di un'operazione: i nuovi elementi selezionati, i risultati di ricerca aggiornati senza cercare di nuovo.</summary>
    /// <param name="selectedAtStart">La selezione all'inizio dell'operazione: se nel frattempo l'utente ne ha fatta un'altra, resta la sua.</param>
    /// <param name="next">Ciò che si seleziona se gli elementi scelti dall'utente sono andati via tutti: vedi After.</param>
    public async Task ShowOutcomeAsync(JobLog log, IReadOnlyList<string>? selectedAtStart = null, string? next = null)
    {
        if (Folder.Length == 0) return;
        var place = log.NewPlaceOf(Folder);
        if (next is not null)
        {
            var gone = log.Done.Where(s => s.Result != s.Source).Select(s => s.Source).ToHashSet(StringComparer.OrdinalIgnoreCase);
            if (SelectedSince(selectedAtStart) || !log.Job.Sources.All(gone.Contains)) next = null;
        }
        if (Search is null)
        {
            if (loadingFolder is not null && loadingFolder != Folder) return; // l'utente sta già andando altrove
            var created = log.Done.Select(s => s.Result).OfType<string>().Where(r => Folder.Equals(Path.GetDirectoryName(r), StringComparison.OrdinalIgnoreCase)).ToArray();
            if (place is null) await RestoreAsync(Folder);
            else if (next is not null) await LoadAsync(place, [next], null, keepNotice: true);
            else await LoadAsync(place, place == Folder && (created.Length == 0 || SelectedSince(selectedAtStart)) ? null : created, null, keepNotice: true);
            return;
        }
        if (place is not null) Folder = place;
        _ = WatchAsync(Folder);
        changedMeanwhile = true; // la cartella sotto i risultati si rilegge all'uscita dalla ricerca
        var (shown, before) = (Items, SelectedPaths);
        var updated = await Task.Run(() => shown.Select(e => (Old: e, Place: log.NewPlaceOf(e.Path)))
            .Select(e => e.Place == e.Old.Path ? e.Old
                : e.Place is null ? null
                : e.Old.IsFolder ? e.Old with { Path = e.Place, Name = Path.GetFileName(e.Place) }
                : FolderReader.FromPath(e.Place)).OfType<Entry>().ToArray());
        if (!ReferenceEquals(shown, Items) || !IsSearching) return;
        Show(updated, Total - (shown.Count - updated.Length), next is not null && SameSelection(before) ? [next] : [.. SelectedPaths.Select(log.NewPlaceOf).OfType<string>()]);
    }

    /// <summary>L'elemento da selezionare quando questi se ne saranno andati: il successivo, o il precedente se erano gli ultimi. Null se non sono quelli selezionati.</summary>
    public string? After(IReadOnlyList<string> leaving)
    {
        var (gone, selected) = (leaving.ToHashSet(StringComparer.OrdinalIgnoreCase), SelectedPaths.ToHashSet(StringComparer.OrdinalIgnoreCase));
        bool Leaves(string path) => gone.Contains(path) || CloudFolders.IsInside(path, leaving);
        if (selected.Count == 0 || !selected.All(Leaves)) return null;
        var last = Items.Count - 1;
        while (last >= 0 && !selected.Contains(Items[last].Path)) last--;
        return (Items.Skip(last + 1).FirstOrDefault(e => !Leaves(e.Path)) ?? Items.Take(Math.Max(last, 0)).Reverse().FirstOrDefault(e => !Leaves(e.Path)))?.Path;
    }

    /// <summary>Vero se la selezione è una scelta nuova dell'utente, e non ciò che resta di quella di prima.</summary>
    bool SelectedSince(IReadOnlyList<string>? before) =>
        before is not null && !SameSelection(before.Intersect(Items.Select(e => e.Path), StringComparer.OrdinalIgnoreCase));

    bool SameSelection(IEnumerable<string> paths) => SelectedPaths.ToHashSet(StringComparer.OrdinalIgnoreCase).SetEquals(paths);

    public async Task RevealAsync(Entry entry)
    {
        if (Path.GetDirectoryName(entry.Path) is { } folder) await OpenAsync(folder, entry.Path);
    }

    public void Dispose()
    {
        disposed = true;
        cancel?.Cancel();
        StopWeighing();
        StopWatching();
        comparing?.Cancel();
    }

    void OnFolderChanged(string folder)
    {
        if (context is null) Apply(); else context.Post(_ => Apply(), null);

        void Apply()
        {
            if (disposed || folder != Folder) return;
            changedMeanwhile = true;
            UpdateIfChanged();
        }
    }

    /// <summary>Rilegge la cartella, ma senza interrompere ciò che l'utente ha chiesto nel frattempo.</summary>
    void UpdateIfChanged()
    {
        if (changedMeanwhile && IsShown && !IsBusy && Search is null) _ = LoadAsync(Folder, null, null, keepNotice: true);
    }

    void StopWatching()
    {
        watchedFolder = "";
        watcher?.Dispose();
        watcher = null;
    }

    async Task WatchAsync(string folder)
    {
        if (folder == watchedFolder || !IsShown) return;
        StopWatching();
        watchedFolder = folder;
        FolderWatcher? created = null;
        try { created = await Task.Run(() => new FolderWatcher(folder, () => OnFolderChanged(folder))); }
        catch (Exception e) when (IsDiskError(e)) { } // senza osservatore resta Ctrl+R
        if (disposed || folder != watchedFolder) created?.Dispose();
        else watcher = created;
    }

    async Task MoveAsync(List<string> from, List<string> to)
    {
        if (from.Count == 0) return;
        var (target, previous) = (from[^1], Folder);
        await LoadAsync(target, [previous], () =>
        {
            from.RemoveAt(from.Count - 1);
            to.Add(previous);
        });
    }

    async Task<bool> LoadAsync(string folder, IReadOnlyList<string>? select, Action? updateHistory, bool keepNotice = false, bool openSurvivor = false)
    {
        var (run, ct) = Begin();
        loadingFolder = folder;
        postponedFolder = null;
        var before = SelectedPaths;
        if (folder == Folder) changedMeanwhile = false;
        try
        {
            var items = await read(folder, showHidden(), ct);
            ((SortColumn, bool), IReadOnlyDictionary<string, long>?) used;
            do
            {
                used = (FolderOrder, folder == Folder ? weights : null); // possono cambiare durante l'attesa
                items = await SortedAsync(Weighted(items, used.Item2), ct);
            } while (used != (FolderOrder, folder == Folder ? weights : null));
            if (run != currentRun) return false;
            if (folder != Folder) changedMeanwhile = false;
            var sameFolder = folder == Folder;
            // Se intanto l'utente ha scelto altro nella stessa cartella, vale la sua scelta: il prossimo comando agirà lì.
            var selection = sameFolder && (select is null || !SameSelection(before)) ? SelectedPaths : select ?? [];
            updateHistory?.Invoke();
            Search = null;
            RestoreOrder();
            LeaveResults();
            if (!keepNotice) Notice = null;
            if (!sameFolder)
            {
                WeighAgain();
                weights = null;
                LeaveGroup();
            }
            Folder = folder;
            _ = WatchAsync(folder);
            Notify(nameof(CanGoBack));
            Notify(nameof(CanGoForward));
            if (!sameFolder || !ReferenceEquals(shownFolder, folderItems) || !items.SequenceEqual(folderItems) || select is not null)
            {
                folderItems = items;
                ShowFolder(selection, reveal: select is not null);
            }
            else if (IsCleaning) _ = CompareAsync(); // può essere stato fermato
            return true;
        }
        catch (OperationCanceledException) { return false; }
        catch (Exception e) when (IsDiskError(e))
        {
            if (run != currentRun) return false;
            var (isFile, survivor) = await Task.Run(() => (File.Exists(folder), FolderWatcher.NearestExisting(folder)));
            if (run != currentRun) return false;
            if (isFile) return await OpenAsync(Path.GetDirectoryName(folder)!, folder);
            if ((openSurvivor || folder == Folder) && survivor != folder)
            {
                if (!await OpenAsync(survivor ?? Environment.GetFolderPath(Environment.SpecialFolder.UserProfile))) return false;
                Notice = survivor is null
                    ? T("Il disco non è più collegato. Ho aperto la tua cartella.", "The drive is no longer connected. Your user folder was opened instead.")
                    : T("La cartella non esiste più. Ho aperto quella superiore.", "The folder no longer exists. The one above it was opened instead.");
                return true;
            }
            Notice = Explain(e);
            return false;
        }
        finally { End(run); }
    }

    void StartWeighing()
    {
        if (weigh is not null && !weighed && weighing is null && !disposed) _ = WeighAsync(weigh, Folder, weighing = new());
    }

    void StopWeighing()
    {
        weighing?.Cancel();
        weighing = null;
    }

    /// <summary>I pesi noti restano finché arrivano quelli nuovi.</summary>
    void WeighAgain()
    {
        StopWeighing();
        weighed = false;
    }

    async Task WeighAsync(WeighFolders weigh, string folder, CancellationTokenSource mine)
    {
        IReadOnlyDictionary<string, long> found = new Dictionary<string, long>();
        try { found = await weigh(folder, mine.Token); }
        catch (OperationCanceledException) { return; }
        catch (Exception e) when (IsDiskError(e)) { } // la colonna resta vuota
        if (mine != weighing) return;
        (weighing, weighed, weights) = (null, true, found);

        IReadOnlyList<Entry> before, sorted;
        (SortColumn, bool) order;
        do
        {
            (before, order) = (folderItems, FolderOrder); // possono cambiare durante l'attesa
            sorted = await SortedAsync(Weighted(before, found), CancellationToken.None);
            if (weights != found || disposed) return; // cartella diversa, o pesi più recenti
        } while (!ReferenceEquals(before, folderItems) || order != FolderOrder);
        if (sorted.SequenceEqual(folderItems)) return;
        folderItems = sorted;
        if (Search is null) ShowFolder(SelectedPaths);
    }

    static IReadOnlyList<Entry> Weighted(IReadOnlyList<Entry> items, IReadOnlyDictionary<string, long>? weights) =>
        weights is null ? items : [.. items.Select(e => e.IsFolder ? e with { Size = weights.GetValueOrDefault(e.Name, -1) } : e)];

    void Show(IReadOnlyList<Entry> items, int total, IReadOnlyList<string> selection)
    {
        if (selection.Count > 0)
        {
            var wanted = selection.ToHashSet(StringComparer.OrdinalIgnoreCase);
            selection = [.. items.Where(e => wanted.Contains(e.Path)).Select(e => e.Path)];
        }
        Items = items;
        Total = total;
        SelectedPaths = selection;
    }

    (SortColumn Sort, bool Descending) FolderOrder => orderBefore ?? (Sort, Descending);

    void RestoreOrder()
    {
        (Sort, Descending) = FolderOrder;
        orderBefore = null;
    }

    Task<IReadOnlyList<Entry>> SortedAsync(IReadOnlyList<Entry> items, CancellationToken ct)
    {
        var order = EntryOrder.By(FolderOrder.Sort, FolderOrder.Descending);
        return Task.Run(() => (IReadOnlyList<Entry>)[.. items.Order(order)], ct);
    }

    /// <summary>Ogni azione annulla la precedente; vale solo il risultato dell'ultima.</summary>
    (int Run, CancellationToken Token) Begin()
    {
        var previous = cancel;
        cancel = new CancellationTokenSource();
        var run = ++currentRun;
        if (loadingFolder is not null && loadingFolder == Folder) changedMeanwhile = true; // rilettura interrotta: va rifatta
        loadingFolder = null;
        IsBusy = true;
        var token = cancel.Token;
        previous?.Cancel(); // per ultimo: esegue subito la coda dell'azione precedente, che deve già sapersi superata
        return (run, token);
    }

    void End(int run)
    {
        if (run != currentRun) return;
        IsBusy = false;
        loadingFolder = null;
        if (contentUnfinished) Coverage = T("Ricerca interrotta: i risultati sono parziali.", "Search stopped: the results are partial.");
        contentUnfinished = false;
        if (Search is null && Folder.Length > 0) StartWeighing(); // qui, perché riparta anche se una cartella non si è aperta
        UpdateIfChanged();
    }

    static bool IsDiskError(Exception e) => e is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException or InvalidDataException;

    static string Explain(Exception e) => e switch
    {
        UnauthorizedAccessException => T("Non hai il permesso di aprire questa cartella.", "You do not have permission to open this folder."),
        DirectoryNotFoundException => T("La cartella non esiste.", "The folder does not exist."),
        InvalidDataException => T("Everything ha dato una risposta che non riesco a leggere.", "Everything gave an answer that could not be read."),
        _ => T("Questa posizione non è raggiungibile.", "This place cannot be reached."),
    };

    void Set<T>(ref T field, T value, [CallerMemberName] string name = "")
    {
        if (EqualityComparer<T>.Default.Equals(field, value)) return;
        field = value;
        Notify(name);
    }

    void Notify(string name) => PropertyChanged?.Invoke(this, new(name));

    sealed class Report<T>(Action<T> action) : IProgress<T>
    {
        void IProgress<T>.Report(T value) => action(value);
    }
}

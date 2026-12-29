namespace Scatto.Core;

/// <summary>Pulizia a gruppi: l'elenco della cartella ristretto a un gruppo di file. Non è una ricerca: tutto il resto funziona come sempre.</summary>
public sealed partial class Pane
{
    CopyFinder copies = new();
    IReadOnlyDictionary<string, string> originals = new Dictionary<string, string>(); // per ogni copia, il file che resta
    CancellationTokenSource? comparing;
    IReadOnlyList<Entry>? shownFolder; // il folderItems da cui viene l'elenco mostrato; null se mostra dei risultati

    public bool IsCleaning { get; private set => Set(ref field, value); }
    public CleanupGroup Group { get; private set => Set(ref field, value); }
    /// <summary>Solo i file modificati da più di un anno.</summary>
    public bool OnlyOld { get; private set => Set(ref field, value); }
    /// <summary>Vero mentre si cercano le copie identiche.</summary>
    public bool IsComparing { get; private set => Set(ref field, value); }
    /// <summary>I gruppi non vuoti, più quello scelto. Vuoto se la pulizia è chiusa.</summary>
    public IReadOnlyList<GroupTotal> Groups { get; private set => Set(ref field, value); } = [];

    public string? OriginalOf(string path) => originals.GetValueOrDefault(path);

    public void ToggleCleanup()
    {
        IsCleaning = !IsCleaning;
        LeaveGroup();
        if (Search is null) ShowFolder(SelectedPaths);
    }

    public void ShowGroup(CleanupGroup group, bool onlyOld)
    {
        (Group, OnlyOld) = (group, onlyOld);
        if (Search is null) ShowFolder(SelectedPaths);
    }

    void LeaveGroup()
    {
        (Group, OnlyOld) = (CleanupGroup.All, false);
        StopComparing();
        copies = new(); // riaprendo si rilegge tutto: un file può cambiare tenendo data e dimensione
    }

    /// <summary>Il file aperto dal confronto terrebbe occupata la cartella.</summary>
    void StopComparing()
    {
        comparing?.Cancel();
        comparing = null;
        IsComparing = false;
    }

    /// <summary>Prima di eliminare delle copie: vero se loro e i loro originali sono ancora quelli dell'elenco. Fuori dal gruppo "Copie" ognuno elimina ciò che vuole.</summary>
    /// <param name="leaving">Ciò che altre operazioni stanno già portando via.</param>
    public async Task<bool> CopiesCanGoAsync(IReadOnlyList<string> paths, IReadOnlyList<string> leaving)
    {
        if (!IsCleaning || Search is not null || Group != CleanupGroup.Copies) return true;
        var (items, kept) = (folderItems, paths.Select(OriginalOf).OfType<string>().ToHashSet());
        return await Task.Run(() =>
        {
            if (kept.Any(path => CloudFolders.IsInside(path, leaving))) return false;
            var involved = kept.Concat(paths).ToHashSet();
            return items.Where(e => involved.Contains(e.Path)).All(e => FolderReader.FromPath(e.Path) is { } now && now.Size == e.Size && now.Modified == e.Modified);
        });
    }

    /// <summary>Mostra la cartella, o il suo gruppo scelto.</summary>
    /// <param name="reveal">La selezione è appena arrivata e deve vedersi: se il gruppo la nasconde, si torna a tutto.</param>
    void ShowFolder(IReadOnlyList<string> selection, bool reveal = false)
    {
        shownFolder = folderItems;
        if (!IsCleaning)
        {
            Groups = [];
            Show(folderItems, folderItems.Count, selection);
            return;
        }
        originals = copies.Known(folderItems);
        var visible = InGroup();
        if (reveal && visible.Count < folderItems.Count)
        {
            var wanted = selection.ToHashSet(StringComparer.OrdinalIgnoreCase);
            if (folderItems.Count(e => wanted.Contains(e.Path)) > visible.Count(e => wanted.Contains(e.Path)))
            {
                (Group, OnlyOld) = (CleanupGroup.All, false);
                visible = folderItems;
            }
        }
        Show(visible, visible.Count, selection);
        Groups = Totals();
        _ = CompareAsync();
    }

    IReadOnlyList<Entry> InGroup()
    {
        if (Group == CleanupGroup.All && !OnlyOld) return folderItems;
        return [.. OldEnough().Where(e => Group == CleanupGroup.All || (Group == CleanupGroup.Copies ? originals.ContainsKey(e.Path) : Cleanup.GroupOf(e) == Group))];
    }

    IEnumerable<Entry> OldEnough()
    {
        var limit = DateTime.Now.AddYears(-1);
        return folderItems.Where(e => !e.IsFolder && (!OnlyOld || e.Modified < limit));
    }

    IReadOnlyList<GroupTotal> Totals()
    {
        var files = OldEnough().ToList();
        return [.. files.Select(e => (Group: Cleanup.GroupOf(e), e.Size)).Concat(files.Where(e => originals.ContainsKey(e.Path)).Select(e => (Group: CleanupGroup.Copies, e.Size)))
            .Concat(Group == CleanupGroup.All ? [] : [(Group, Size: -1L)])
            .GroupBy(e => e.Group).OrderBy(g => g.Key)
            .Select(g => new GroupTotal(g.Key, g.Count(e => e.Size >= 0), g.Sum(e => Math.Max(e.Size, 0))))];
    }

    /// <summary>Cerca le copie senza far aspettare nessuno; ciò che era già letto non si rilegge.</summary>
    async Task CompareAsync()
    {
        if (comparing is not null || !IsShown) return; // quello in corso non si interrompe: con file sempre in arrivo non finirebbe mai
        IsComparing = copies.HasUnread(folderItems);
        if (!IsComparing) return;
        var mine = comparing = new();
        var compared = folderItems;
        var found = false;
        try { found = await copies.ReadAsync(compared, mine.Token); }
        catch (OperationCanceledException) { }
        if (mine != comparing || disposed) return;
        comparing = null;
        IsComparing = false;
        if ((found || !ReferenceEquals(compared, folderItems)) && Search is null) ShowFolder(SelectedPaths);
    }
}

using System.IO.Enumeration;

namespace Scatto.Core;

public delegate Task<EverythingResult?> EverythingQuery(string query, int max, SortColumn sort, bool descending, CancellationToken ct);

public enum SearchSource
{
    Everything,
    /// <summary>Everything non risponde: si scorre la cartella attiva.</summary>
    FolderScan,
    /// <summary>Everything risponde ma non conosce la cartella, per esempio in rete.</summary>
    UnindexedScan,
}

public sealed record SearchRequest(string Text, string ActiveFolder, bool Everywhere, SortColumn Sort, bool Descending);
public sealed record SearchUpdate(IReadOnlyList<Entry> Items, int Total, SearchSource Source, bool Final);

/// <summary>Cerca per nome. Gli aggiornamenti arrivano sempre nel contesto di chi chiama.</summary>
public sealed class NameSearch(EverythingQuery query)
{
    const int FirstResults = 200, MaxResults = 100_000;

    public async Task RunAsync(SearchRequest request, IProgress<SearchUpdate> progress, CancellationToken ct)
    {
        var text = request.Text.Trim();
        if (text.Length == 0) return;

        var folder = '"' + Path.TrimEndingDirectorySeparator(request.ActiveFolder).TrimEnd('\\') + "\\\"";
        var scoped = request.Everywhere ? text : $"{folder} <{text}>";
        Task<EverythingResult?> Ask(string q, int max) => query(q, max, request.Sort, request.Descending, ct);

        var first = await Ask(scoped, FirstResults);
        if (first is null)
        {
            await ScanAsync(request, text, SearchSource.FolderScan, progress, ct);
            return;
        }
        if (first.Total == 0 && !request.Everywhere && await Ask(folder, 1) is { Total: 0 })
        {
            await ScanAsync(request, text, SearchSource.UnindexedScan, progress, ct);
            return;
        }

        var complete = first.Total <= first.Items.Count;
        progress.Report(new(first.Items, first.Total, SearchSource.Everything, complete));
        if (complete) return;

        await Task.Delay(150, ct); // chi sta ancora scrivendo non aspetta l'elenco completo
        var all = await Ask(scoped, MaxResults) ?? first;
        progress.Report(new(all.Items, all.Total, SearchSource.Everything, true));
    }

    static async Task ScanAsync(SearchRequest request, string text, SearchSource source, IProgress<SearchUpdate> progress, CancellationToken ct)
    {
        var words = text.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        var found = new List<Entry>();
        var scan = Task.Run(() =>
        {
            foreach (var entry in Matches(request.ActiveFolder, words))
            {
                ct.ThrowIfCancellationRequested();
                if (entry is null) continue;
                lock (found) found.Add(entry);
                if (found.Count == MaxResults) return;
            }
        }, ct);

        var reported = 0;
        while (await Task.WhenAny(scan, Task.Delay(100, ct)) != scan)
        {
            ct.ThrowIfCancellationRequested();
            if (Snapshot() is { } partial && partial.Length > reported)
                progress.Report(new(partial, reported = partial.Length, source, false));
        }
        await scan;
        ct.ThrowIfCancellationRequested();

        var order = EntryOrder.By(request.Sort, request.Descending);
        var sorted = await Task.Run(() => Snapshot().Order(order).ToArray(), ct);
        progress.Report(new(sorted, sorted.Length, source, true));

        Entry[] Snapshot() { lock (found) return [.. found]; }
    }

    /// <summary>Un null per ogni elemento che non corrisponde, così chi scorre può accorgersi dell'annullamento.</summary>
    static FileSystemEnumerable<Entry?> Matches(string folder, string[] words) =>
        new(folder, (ref FileSystemEntry e) => IsMatch(e.FileName, words) ? FolderReader.ToEntry(ref e) : null,
            new EnumerationOptions { RecurseSubdirectories = true, IgnoreInaccessible = true, AttributesToSkip = 0 })
        {
            ShouldRecursePredicate = FolderReader.IsNotLink,
        };

    static bool IsMatch(ReadOnlySpan<char> name, string[] words)
    {
        foreach (var word in words)
            if (!name.Contains(word, StringComparison.CurrentCultureIgnoreCase)) return false;
        return true;
    }
}

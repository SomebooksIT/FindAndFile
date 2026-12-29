namespace Scatto.Core;

/// <summary>Segnala che una cartella è cambiata, al massimo ogni 200 ms. Le chiamate arrivano da un thread di servizio.</summary>
public sealed class FolderWatcher : IDisposable
{
    static readonly TimeSpan Pause = TimeSpan.FromMilliseconds(200);

    readonly FileSystemWatcher watcher;
    readonly Timer timer;
    readonly Action changed;
    int scheduled;
    volatile bool disposed;

    public FolderWatcher(string folder, Action changed)
    {
        this.changed = changed;
        timer = new Timer(_ => Fire());
        watcher = new FileSystemWatcher(folder)
        {
            InternalBufferSize = 64 * 1024,
            NotifyFilter = NotifyFilters.FileName | NotifyFilters.DirectoryName | NotifyFilters.Size | NotifyFilters.LastWrite,
        };
        watcher.Created += (_, _) => Schedule();
        watcher.Deleted += (_, _) => Schedule();
        watcher.Changed += (_, _) => Schedule();
        watcher.Renamed += (_, _) => Schedule();
        watcher.Error += (_, e) =>
        {
            // Troppi eventi insieme: l'osservatore continua a funzionare, basta rileggere. Altrimenti la cartella è
            // eliminata o scollegata, e finché l'osservatore la tiene aperta Windows non la toglie davvero.
            if (e.GetException() is not InternalBufferOverflowException) watcher.Dispose();
            Schedule();
        };
        watcher.EnableRaisingEvents = true;
    }

    /// <summary>La cartella stessa o la più vicina che esiste ancora; null se manca l'intera unità.</summary>
    public static string? NearestExisting(string path)
    {
        for (var folder = path; !string.IsNullOrEmpty(folder); folder = Path.GetDirectoryName(folder))
            if (Directory.Exists(folder)) return folder;
        return null;
    }

    void Schedule()
    {
        if (!disposed && Interlocked.Exchange(ref scheduled, 1) == 0) timer.Change(Pause, Timeout.InfiniteTimeSpan);
    }

    void Fire()
    {
        Interlocked.Exchange(ref scheduled, 0);
        if (!disposed) changed();
    }

    public void Dispose()
    {
        disposed = true;
        watcher.Dispose();
        timer.Dispose();
    }
}

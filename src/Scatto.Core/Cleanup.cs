using System.Collections.Concurrent;
using System.Security.Cryptography;
using System.Text.RegularExpressions;

namespace Scatto.Core;

public enum CleanupGroup { All, Programs, Copies, Archives, Documents, Pictures, Media, Other }

public sealed record GroupTotal(CleanupGroup Group, int Count, long Size)
{
    public string SizeText => new Entry("", "", false, Size, default, default).SizeText;
}

public static class Cleanup
{
    /// <summary>Il gruppo per tipo. "Copies" è a parte: dipende dagli altri file, vedi CopyFinder.</summary>
    public static CleanupGroup GroupOf(Entry file) => file.Extension.ToLowerInvariant() switch
    {
        ".exe" or ".msi" or ".msix" or ".msixbundle" or ".appx" or ".appxbundle" => CleanupGroup.Programs,
        ".zip" or ".7z" or ".rar" or ".tar" or ".gz" or ".tgz" or ".iso" or ".img" => CleanupGroup.Archives,
        ".doc" or ".docx" or ".docm" or ".dot" or ".dotx" or ".xls" or ".xlsx" or ".xlsm" or ".xlsb" or ".xltx" or ".ppt" or ".pptx" or ".pptm" or ".ppsx"
            or ".pdf" or ".odt" or ".ods" or ".odp" or ".rtf" or ".csv" or ".txt" => CleanupGroup.Documents,
        ".jpg" or ".jpeg" or ".png" or ".gif" or ".webp" or ".heic" or ".bmp" or ".tif" or ".tiff" or ".svg" => CleanupGroup.Pictures,
        ".mp4" or ".mov" or ".mkv" or ".avi" or ".webm" or ".mp3" or ".m4a" or ".wav" or ".flac" => CleanupGroup.Media,
        _ => CleanupGroup.Other,
    };
}

/// <summary>Riconosce i file con lo stesso contenuto. Ricorda ciò che ha già letto: un aggiornamento della cartella rilegge solo il nuovo.</summary>
public sealed partial class CopyFinder
{
    readonly ConcurrentDictionary<(string Path, long Size, DateTime Modified), string> prints = [];

    /// <returns>Vero se ha letto qualcosa di nuovo.</returns>
    public Task<bool> ReadAsync(IReadOnlyList<Entry> items, CancellationToken ct) => Task.Run(async () =>
    {
        var found = false;
        foreach (var file in Candidates(items))
        {
            if (prints.ContainsKey(Key(file)) || await PrintAsync(file, ct) is not { } print) continue;
            prints[Key(file)] = print;
            found = true;
        }
        return found;
    }, ct);

    public bool HasUnread(IReadOnlyList<Entry> items) => Candidates(items).Any(f => !prints.ContainsKey(Key(f)));

    /// <summary>Per ogni copia di troppo, il file che resta. Subito, e solo tra i file già letti.</summary>
    public IReadOnlyDictionary<string, string> Known(IReadOnlyList<Entry> items)
    {
        var copies = new Dictionary<string, string>(); // maiuscole comprese: alcune cartelle le distinguono
        if (prints.IsEmpty) return copies;
        foreach (var same in Candidates(items).Where(f => prints.ContainsKey(Key(f))).GroupBy(f => prints[Key(f)]))
        {
            var ordered = same.OrderBy(f => CopyName().IsMatch(Path.GetFileNameWithoutExtension(f.Name))).ThenBy(f => f.Modified).ThenBy(f => f.Name.Length).ThenBy(f => f.Name, StringComparer.Ordinal).ToArray();
            foreach (var copy in ordered.Skip(1)) copies[copy.Path] = ordered[0].Path;
        }
        return copies;
    }

    /// <summary>Solo i file della stessa dimensione possono essere uguali. Quelli solo online non si aprono: andrebbero scaricati.</summary>
    static IEnumerable<Entry> Candidates(IReadOnlyList<Entry> items) =>
        items.Where(e => e is { IsFolder: false, Size: > 0, IsCloudOnly: false }).GroupBy(e => e.Size).Where(g => g.Skip(1).Any()).SelectMany(g => g);

    static (string, long, DateTime) Key(Entry file) => (file.Path, file.Size, file.Modified);

    /// <summary>Null se non si legge, se è un collegamento, o se non è più il file dell'elenco.</summary>
    static async Task<string?> PrintAsync(Entry file, CancellationToken ct)
    {
        try
        {
            var now = new FileInfo(file.Path); // l'elenco può essere di prima: intanto il file può essere passato solo online
            if (!now.Exists || Entry.IsOnlineOnly(now.Attributes) || now.LinkTarget is not null || now.Length != file.Size || now.LastWriteTime != file.Modified) return null;
            await using var content = new FileStream(file.Path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, 1 << 16, FileOptions.Asynchronous | FileOptions.SequentialScan);
            var print = Convert.ToHexString(await SHA256.HashDataAsync(content, ct));
            return content.Length == file.Size && File.GetLastWriteTime(content.SafeFileHandle) == file.Modified ? print : null;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentOutOfRangeException) { return null; } // l'ultima: data non valida sul disco
    }

    [GeneratedRegex(@"(\(\d+\)| - (Copia|Copy)( \(\d+\))?)$", RegexOptions.IgnoreCase)] private static partial Regex CopyName();
}

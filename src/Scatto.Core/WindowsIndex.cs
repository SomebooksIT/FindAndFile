using System.Runtime.InteropServices;

namespace Scatto.Core;

public enum IndexStatus
{
    Ok,
    /// <summary>L'indice risponde, ma della cartella chiesta non conosce nessun file.</summary>
    NothingIndexed,
    /// <summary>L'indice contiene solo parole: un termine fatto di simboli non si può cercare.</summary>
    OnlySymbols,
    Unavailable,
}

public sealed record IndexResult(IReadOnlyList<string> Paths, IndexStatus Status, bool Truncated = false);

/// <param name="folder">null per cercare ovunque.</param>
public delegate Task<IndexResult> IndexQuery(IReadOnlyList<ContentTerm> terms, string? folder, CancellationToken ct);

/// <summary>Il contenuto dei documenti secondo l'indice di Windows, che si interroga con ADODB: fa parte di Windows.</summary>
public static class WindowsIndex
{
    public const int MaxResults = 5000;
    const int NoSearchableWords = unchecked((int)0x80041605);

    public static Task<IndexResult> SearchAsync(IReadOnlyList<ContentTerm> terms, string? folder, CancellationToken ct) => Task.Run(() =>
    {
        if (terms.Any(t => !t.Text.Any(char.IsLetterOrDigit))) return new IndexResult([], IndexStatus.OnlySymbols);
        dynamic? connection = null;
        try
        {
            if (Type.GetTypeFromProgID("ADODB.Connection") is not { } type) return new IndexResult([], IndexStatus.Unavailable);
            connection = Activator.CreateInstance(type)!;
            connection.CommandTimeout = 20;
            connection.Open("Provider=Search.CollatorDSO;Extended Properties='Application=Windows';");

            List<string> paths = Read(connection, Sql(terms, folder, MaxResults + 1), ct);
            if (paths.Count > MaxResults) return new IndexResult(paths[..MaxResults], IndexStatus.Ok, Truncated: true);
            if (paths.Count == 0 && folder is not null)
            {
                // Di una cartella esclusa l'indice può conoscere comunque il nome: contano solo i file.
                List<string> anyFile = Read(connection, $"SELECT TOP 1 System.ItemUrl FROM SystemIndex WHERE {Scope(folder)} AND System.ItemType <> 'Directory'", ct);
                if (anyFile.Count == 0) return new IndexResult([], IndexStatus.NothingIndexed);
            }
            return new IndexResult(paths, IndexStatus.Ok);
        }
        catch (COMException e)
        {
            return new IndexResult([], e.HResult == NoSearchableWords ? IndexStatus.OnlySymbols : IndexStatus.Unavailable);
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            return new IndexResult([], IndexStatus.Unavailable); // .NET traduce alcuni errori COM in altri tipi
        }
        finally
        {
            if (connection is not null) Marshal.FinalReleaseComObject(connection); // chiude anche la connessione
        }
    }, ct);

    internal static string Sql(IReadOnlyList<ContentTerm> terms, string? folder, int top)
    {
        // Un termine non contiene mai virgolette: le toglie ContentQuery.
        var words = string.Join(" AND ", terms.Select(t => t.Phrase ? $"\"{t.Text}\"" : $"\"{t.Text}*\""));
        return $"SELECT TOP {top} System.ItemUrl FROM SystemIndex WHERE {Scope(folder)} AND CONTAINS(System.Search.Contents,'{Escape(words)}')";
    }

    static string Scope(string? folder) => $"SCOPE='file:{Escape(folder?.Replace('\\', '/') ?? "")}'";

    static string Escape(string text) => text.Replace("'", "''");

    static List<string> Read(dynamic connection, string sql, CancellationToken ct)
    {
        const string prefix = "file:";
        var paths = new List<string>();
        dynamic records = connection.Execute(sql);
        while (!records.EOF)
        {
            ct.ThrowIfCancellationRequested();
            foreach (var value in (object[,])records.GetRows(500))
                if (value is string url && url.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
                    paths.Add(url[prefix.Length..].Replace('/', '\\'));
        }
        return paths;
    }
}

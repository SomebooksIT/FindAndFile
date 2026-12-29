using System.IO.Enumeration;
using Microsoft.Win32;

namespace Scatto.Core;

public static class FolderReader
{
    static readonly EnumerationOptions Everything = new() { AttributesToSkip = 0, IgnoreInaccessible = false };

    /// <summary>Elenca una cartella senza aprire i file, che quindi non vengono mai scaricati da OneDrive.</summary>
    public static Task<IReadOnlyList<Entry>> ReadAsync(string path, bool showHidden, CancellationToken ct) => Task.Run(() =>
    {
        var entries = new List<Entry>();
        foreach (var entry in new FileSystemEnumerable<Entry>(path, ToEntry, Everything)
                 { ShouldIncludePredicate = (ref FileSystemEntry e) => IsShown(e.Attributes, showHidden) })
        {
            ct.ThrowIfCancellationRequested();
            entries.Add(entry);
        }
        return (IReadOnlyList<Entry>)entries;
    }, ct);

    /// <summary>L'impostazione "Elementi nascosti" di Esplora file.</summary>
    public static bool ExplorerShowsHidden() =>
        Registry.GetValue(@"HKEY_CURRENT_USER\Software\Microsoft\Windows\CurrentVersion\Explorer\Advanced", "Hidden", 2) is 1;

    internal static Entry ToEntry(ref FileSystemEntry e) => new(
        e.ToFullPath(), e.FileName.ToString(), e.IsDirectory, e.IsDirectory ? -1 : e.Length,
        Modified(ref e), e.Attributes);

    /// <summary>Un file di cui si conosce il percorso, letto senza aprirlo. Null se non esiste.</summary>
    public static Entry? FromPath(string path)
    {
        var file = new FileInfo(path);
        try { return file.Exists ? new(path, file.Name, false, file.Length, Modified(file), file.Attributes) : null; }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return null; }
    }

    static DateTime Modified(FileInfo file)
    {
        try { return file.LastWriteTime; }
        catch (ArgumentOutOfRangeException) { return default; }
    }

    static DateTime Modified(ref FileSystemEntry e)
    {
        try { return e.LastWriteTimeUtc.LocalDateTime; }
        catch (ArgumentOutOfRangeException) { return default; } // data non valida sul disco: il file si mostra comunque
    }

    /// <summary>Le scansioni non attraversano giunzioni e collegamenti. Le cartelle OneDrive possono avere lo stesso attributo: decide la destinazione.</summary>
    internal static bool IsNotLink(ref FileSystemEntry e) =>
        (e.Attributes & FileAttributes.ReparsePoint) == 0 || new DirectoryInfo(e.ToFullPath()).LinkTarget is null;

    internal static bool IsShown(FileAttributes attributes, bool showHidden)
    {
        const FileAttributes protectedFile = FileAttributes.Hidden | FileAttributes.System;
        return (attributes & protectedFile) != protectedFile && (showHidden || (attributes & FileAttributes.Hidden) == 0);
    }
}

using System.Runtime.InteropServices;

namespace Scatto.Core;

public enum SortColumn { Name, Size, Type, Modified }

public static class EntryOrder
{
    /// <summary>Le cartelle restano prima dei file in entrambi i versi. A parità decide il nome.</summary>
    public static IComparer<Entry> By(SortColumn column, bool descending) => Comparer<Entry>.Create((a, b) =>
    {
        if (a.IsFolder != b.IsFolder) return a.IsFolder ? -1 : 1;
        var result = column switch
        {
            SortColumn.Size => a.Size.CompareTo(b.Size),
            SortColumn.Type => StrCmpLogicalW(a.Extension, b.Extension),
            SortColumn.Modified => a.Modified.CompareTo(b.Modified),
            _ => 0,
        };
        if (result == 0) result = StrCmpLogicalW(a.Name, b.Name);
        return descending ? -result : result;
    });

    // Lo stesso ordine di Esplora file.
    [DllImport("shlwapi.dll", CharSet = CharSet.Unicode)]
    static extern int StrCmpLogicalW(string a, string b);
}

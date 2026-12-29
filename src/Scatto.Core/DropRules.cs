namespace Scatto.Core;

/// <summary>Che cosa succede rilasciando dei file, con le stesse regole di Esplora file.</summary>
public static class DropRules
{
    /// <summary>Null se lì non si può rilasciare, o non cambierebbe nulla.</summary>
    /// <param name="canMove">Falso se il programma da cui arrivano permette solo di copiarli.</param>
    public static JobKind? Decide(IReadOnlyList<string> sources, string? target, bool ctrl, bool shift, bool canMove = true)
    {
        if (sources.Count == 0 || string.IsNullOrEmpty(target) || CloudFolders.IsInside(target, sources)) return null;
        var copy = !canMove || ctrl || !shift && !sources.All(s => SameDisk(s, target));
        if (copy) return JobKind.Copy;
        var folder = target.TrimEnd('\\');
        return sources.All(s => string.Equals(Path.GetDirectoryName(s.TrimEnd('\\'))?.TrimEnd('\\'), folder, StringComparison.OrdinalIgnoreCase)) ? null : JobKind.Move;
    }

    static bool SameDisk(string a, string b) => string.Equals(Path.GetPathRoot(a), Path.GetPathRoot(b), StringComparison.OrdinalIgnoreCase);

    public static string Describe(JobKind kind, int count, string target) =>
        T($"Rilascia per {(kind == JobKind.Copy ? "copiare" : "spostare")} {(count == 1 ? "l'elemento" : $"{Number(count)} elementi")} in {Quoted(FileOperations.NameOf(target))}.",
            $"Drop to {(kind == JobKind.Copy ? "copy" : "move")} {(count == 1 ? "the item" : $"{Number(count)} items")} to {Quoted(FileOperations.NameOf(target))}.") +
        (kind == JobKind.Move ? T(" Tieni premuto Ctrl per copiare.", " Hold Ctrl to copy.") : "");
}

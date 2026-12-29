namespace Scatto.Core;

/// <summary>Che cosa si può fare adesso e come si chiama, secondo ciò che i pannelli mostrano.</summary>
/// <param name="Destination">Dove vanno copia e spostamento; null se la cartella va scelta.</param>
public sealed record CommandState(bool HasSelection, bool CanRename, bool CanCreate, string? Destination, string CopyText, string MoveText, string Hint)
{
    public static CommandState For(Pane active, Pane? other, bool otherIsRight)
    {
        var count = active.SelectedPaths.Count;
        var destination = other is { IsSearching: false, Folder.Length: > 0 } && !other.Folder.Equals(active.IsSearching ? null : active.Folder, StringComparison.OrdinalIgnoreCase) ? other.Folder : null;
        var side = otherIsRight ? T("a destra", "to the right") : T("a sinistra", "to the left");
        var (copy, move) = destination is null ? (T("Copia in…", "Copy to…"), T("Sposta in…", "Move to…")) : ($"{T("Copia", "Copy")} {side}", $"{T("Sposta", "Move")} {side}");
        return new(count > 0, count == 1, !active.IsSearching && active.Folder.Length > 0, destination, copy, move, Hint());

        string Hint()
        {
            if (count == 0)
                return active.IsSearching ? T("Doppio clic su un risultato per aprirlo. Con Ctrl+Invio vai alla cartella che lo contiene.", "Double-click a result to open it. Ctrl+Enter takes you to the folder it is in.")
                    : T("Seleziona un file o una cartella per copiare, spostare, rinominare o eliminare. Doppio clic per aprire.", "Select a file or folder to copy, move, rename or delete it. Double-click to open it.");
            var what = T($"{Number(count)} elementi selezionati.", $"{Number(count)} items selected.");
            if (count == 1)
            {
                var entry = active.Items.FirstOrDefault(e => e.Path.Equals(active.SelectedPaths[0], StringComparison.OrdinalIgnoreCase));
                what = Quoted(FileOperations.NameOf(active.SelectedPaths[0])) + (entry is { IsFolder: false } ? $" ({entry.SizeText})." : ".");
            }
            if (destination is null)
                return T($"{what} Con «{copy}» e «{move}» scegli tu la cartella. Puoi anche trascinare.",
                    $"{what} With “{copy}” and “{move}” you choose the folder. You can also drag.");
            var folder = Quoted(FileOperations.NameOf(destination));
            return count == 1
                ? T($"{what} «{copy}» ne mette una copia in {folder}, «{move}» ce lo porta. Puoi anche trascinarlo.",
                    $"{what} “{copy}” puts a copy in {folder} and “{move}” moves it there. You can also drag it.")
                : T($"{what} «{copy}» ne mette una copia in {folder}, «{move}» ce li porta. Puoi anche trascinarli.",
                    $"{what} “{copy}” puts copies in {folder} and “{move}” moves them there. You can also drag them.");
        }
    }
}

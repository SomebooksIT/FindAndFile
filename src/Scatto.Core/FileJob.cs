namespace Scatto.Core;

public enum JobKind { Copy, Move, Rename, NewFolder, NewFile, Recycle, Delete, Undo }

/// <summary>Un'operazione chiesta dall'utente.</summary>
/// <param name="Target">La cartella di destinazione, per copia, spostamento e nuovi elementi.</param>
/// <param name="Name">Il nome scelto, per rinomina e nuovi elementi.</param>
/// <param name="UndoOf">Il registro dell'operazione da annullare.</param>
/// <param name="PermanentOk">L'utente sa che questi elementi possono non passare dal cestino, per esempio i file OneDrive solo online.</param>
public sealed record FileJob(JobKind Kind, IReadOnlyList<string> Sources, string? Target = null, string? Name = null, string? UndoOf = null, bool PermanentOk = false);

/// <summary>Un elemento principale già trattato; ciò che contiene una cartella non compare.</summary>
/// <param name="Result">Dov'è adesso, anche nel cestino. Null se non è più recuperabile dal PC.</param>
/// <param name="Existed">C'era già qualcosa in quel posto: è stato unito o sostituito.</param>
/// <param name="Error">Null se è riuscito.</param>
/// <param name="NoBin">Non toccato: qui il cestino non c'è e sarebbe andato perso.</param>
public sealed record JobStep(string Source, string? Result, bool Existed = false, string? Error = null, bool NoBin = false);

/// <param name="Aborted">Interrotta dall'utente o da un errore: qualcosa può non essere stato fatto.</param>
public sealed record JobEnd(bool Aborted, string? Error);

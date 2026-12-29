namespace Scatto.Core;

/// <param name="Error">Perché il nome non si può usare, oppure null.</param>
/// <param name="Warning">Il nome si può usare, ma l'utente deve sapere una cosa.</param>
public sealed record NameCheck(string? Error, string? Warning = null);

public static class FileNames
{
    static readonly HashSet<string> Reserved = new(
        ["CON", "PRN", "AUX", "NUL", .. Enumerable.Range(1, 9).SelectMany(i => new[] { $"COM{i}", $"LPT{i}" })], StringComparer.OrdinalIgnoreCase);

    /// <summary>Gli spazi all'inizio e alla fine sono quasi sempre una svista.</summary>
    public static string Clean(string name) => name.Trim();

    /// <param name="taken">I nomi già presenti nella cartella.</param>
    /// <param name="current">Il nome attuale, se si sta rinominando.</param>
    public static NameCheck Check(string name, IEnumerable<string> taken, string? current, bool isFolder = false)
    {
        name = Clean(name);
        if (name.Length == 0) return new(T("Scrivi un nome.", "Type a name."));
        if (name.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0) return new(T("Un nome non può contenere questi caratteri:  \\  /  :  *  ?  \"  <  >  |", "A name cannot contain these characters:  \\  /  :  *  ?  \"  <  >  |"));
        if (name.EndsWith('.')) return new(T("Un nome non può finire con un punto.", "A name cannot end with a dot."));
        if (name.Length > 255) return new(T("Il nome è troppo lungo.", "The name is too long."));
        if (Reserved.Contains(name.Split('.')[0])) return new(T($"«{name.Split('.')[0]}» è un nome riservato a Windows: scegline un altro.", $"“{name.Split('.')[0]}” is a name reserved by Windows: choose another one."));
        if (!name.Equals(current, StringComparison.OrdinalIgnoreCase) && taken.Contains(name, StringComparer.OrdinalIgnoreCase)) return new(T($"In questa cartella c'è già «{name}».", $"This folder already contains “{name}”."));
        if (current is not null && !isFolder && Path.GetExtension(current) is { Length: > 0 } before && !before.Equals(Path.GetExtension(name), StringComparison.OrdinalIgnoreCase))
            return new(null, T($"Senza «{before}» alla fine, Windows potrebbe non sapere più con quale programma aprire il file.", $"Without “{before}” at the end, Windows may no longer know which program opens the file."));
        return new(null);
    }

    /// <summary>Il nome dato, o lo stesso con un numero se è occupato.</summary>
    public static string Free(string name, IEnumerable<string> taken)
    {
        var used = taken.ToHashSet(StringComparer.OrdinalIgnoreCase);
        var candidate = name;
        for (var i = 2; used.Contains(candidate); i++) candidate = $"{Path.GetFileNameWithoutExtension(name)} ({i}){Path.GetExtension(name)}";
        return candidate;
    }
}

namespace Scatto.Core;

/// <summary>Una parola, o una frase esatta se scritta tra virgolette.</summary>
public sealed record ContentTerm(string Text, bool Phrase);

public static class ContentQuery
{
    /// <summary>Una virgoletta non chiusa vale fino alla fine del testo.</summary>
    public static IReadOnlyList<ContentTerm> Parse(string text)
    {
        var terms = new List<ContentTerm>();
        var parts = text.Split('"');
        for (var i = 0; i < parts.Length; i++)
        {
            var quoted = i % 2 == 1;
            if (quoted && parts[i].Trim() is { Length: > 0 } phrase) terms.Add(new(phrase, true));
            else if (!quoted) terms.AddRange(parts[i].Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries).Select(w => new ContentTerm(w, false)));
        }
        return terms;
    }
}

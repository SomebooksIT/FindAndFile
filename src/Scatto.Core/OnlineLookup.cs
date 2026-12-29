using System.Security.Cryptography;

namespace Scatto.Core;

/// <summary>L'indirizzo da aprire nel browser per saperne di più: l'app non invia nulla da sola.</summary>
public static class OnlineLookup
{
    const long Largest = 650L << 20; // VirusTotal non accetta file più grandi

    /// <summary>I programmi si riconoscono dall'impronta. Se non si può calcolare si cerca il nome: un file che sta solo online andrebbe scaricato, uno bloccato non si legge.</summary>
    static bool ByFingerprint(string path)
    {
        if (!FileKinds.IsProgram(path) || FolderReader.FromPath(path) is not { IsCloudOnly: false, Size: <= Largest }) return false;
        try { using var file = Open(path); return true; }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return false; }
    }

    static FileStream Open(string path) => new(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);

    public static async Task<Uri> UrlAsync(string path, CancellationToken ct)
    {
        if (!ByFingerprint(path)) return new($"https://duckduckgo.com/?q={Uri.EscapeDataString($"\"{Path.GetFileName(path)}\"")}");
        await using var file = Open(path);
        return new($"https://www.virustotal.com/gui/file/{Convert.ToHexStringLower(await SHA256.HashDataAsync(file, ct).ConfigureAwait(false))}");
    }

    public static string Explain(string path) => ByFingerprint(path)
        ? T("«Cerca online» apre VirusTotal nel browser: riceve solo l'impronta del file, non il file, e dice anche se è pericoloso.", "“Search online” opens VirusTotal in your browser: it only receives the file's fingerprint, not the file, and also tells you if it is dangerous.")
        : T("«Cerca online» apre una ricerca nel browser con il nome del file.", "“Search online” opens a web search for the file's name in your browser.");
}

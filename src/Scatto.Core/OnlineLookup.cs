using System.Security.Cryptography;

namespace Scatto.Core;

/// <summary>L'indirizzo da aprire nel browser per saperne di più: l'app non invia nulla da sola.</summary>
public static class OnlineLookup
{
    /// <summary>I programmi si riconoscono dall'impronta. Un file che sta solo online andrebbe scaricato per calcolarla: si cerca il nome.</summary>
    static bool ByFingerprint(string path) => FileKinds.IsProgram(path) && FolderReader.FromPath(path) is { IsCloudOnly: false };

    public static async Task<Uri> UrlAsync(string path, CancellationToken ct)
    {
        if (!ByFingerprint(path)) return new($"https://duckduckgo.com/?q={Uri.EscapeDataString($"\"{Path.GetFileName(path)}\"")}");
        await using var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        return new($"https://www.virustotal.com/gui/file/{Convert.ToHexStringLower(await SHA256.HashDataAsync(file, ct).ConfigureAwait(false))}");
    }

    public static string Explain(string path) => ByFingerprint(path)
        ? T("«Cerca online» apre VirusTotal nel browser: riceve solo l'impronta del file, non il file, e dice anche se è pericoloso.", "“Search online” opens VirusTotal in your browser: it only receives the file's fingerprint, not the file, and also tells you if it is dangerous.")
        : T("«Cerca online» apre una ricerca nel browser con il nome del file.", "“Search online” opens a web search for the file's name in your browser.");
}

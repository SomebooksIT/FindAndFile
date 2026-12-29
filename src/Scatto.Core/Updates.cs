using System.Security.Cryptography;
using System.Text.Json;

namespace Scatto.Core;

/// <summary>Una versione pubblicata, con ciò che serve a riconoscerne il file.</summary>
public sealed record Release(Version Version, Uri Url, long Size, string Sha256);

/// <summary>Le versioni nuove su GitHub. È l'unico punto dell'app che usa la rete, e non invia nulla su file e utente.</summary>
public sealed class Updates(HttpClient http, Version current, string folder)
{
    public const string Page = "https://github.com/SomebooksIT/FindAndFile";
    const string Latest = "https://api.github.com/repos/SomebooksIT/FindAndFile/releases/latest";
    static readonly TimeSpan Silence = TimeSpan.FromMinutes(1);
    const string FileName = "FindAndFile-Setup.exe";

    public string Current => current.ToString(3);

    /// <summary>Null se non c'è nulla di nuovo; <see cref="HttpRequestException"/> se GitHub non risponde o la risposta non si capisce.</summary>
    public async Task<Release?> CheckAsync(CancellationToken ct)
    {
        Clean();
        using var request = Get(Latest);
        using var response = await http.SendAsync(request, ct).ConfigureAwait(false);
        response.EnsureSuccessStatusCode();
        var found = Parse(await response.Content.ReadAsStringAsync(ct).ConfigureAwait(false)) ?? throw new HttpRequestException("Risposta non riconosciuta");
        return found.Version > Version.Parse(Current) ? found : null;
    }

    static Release? Parse(string json)
    {
        try
        {
            using var document = JsonDocument.Parse(json);
            var release = document.RootElement;
            if (!Version.TryParse(release.GetProperty("tag_name").GetString()?.TrimStart('v'), out var version)) return null;
            foreach (var asset in release.GetProperty("assets").EnumerateArray())
                if (asset.GetProperty("name").GetString() == FileName
                    && asset.GetProperty("digest").GetString() is { } digest && digest.StartsWith("sha256:")
                    && asset.GetProperty("browser_download_url").GetString() is { } url && url.StartsWith(Page + "/releases/download/"))
                    return new(version, new(url), asset.GetProperty("size").GetInt64(), digest["sha256:".Length..]);
        }
        catch (Exception e) when (e is JsonException or KeyNotFoundException or InvalidOperationException or FormatException) { } // GitHub ha cambiato qualcosa
        return null;
    }

    /// <summary>Restituisce il file solo se è identico a quello pubblicato, altrimenti <see cref="InvalidDataException"/>.</summary>
    public async Task<string> DownloadAsync(Release release, IProgress<int> progress, CancellationToken ct)
    {
        Directory.CreateDirectory(folder);
        using var patience = CancellationTokenSource.CreateLinkedTokenSource(ct); // una connessione può morire senza dirlo
        var file = Path.Combine(folder, FileName);
        try
        {
            using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
            using (var request = Get(release.Url.ToString()))
            using (var response = await http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, patience.Token).ConfigureAwait(false))
            {
                response.EnsureSuccessStatusCode();
                await using var from = await response.Content.ReadAsStreamAsync(patience.Token).ConfigureAwait(false);
                await using var to = File.Create(file);
                var (buffer, done, shown) = (new byte[81920], 0L, -1);
                patience.CancelAfter(Silence);
                for (int read; done <= release.Size && (read = await from.ReadAsync(buffer, patience.Token).ConfigureAwait(false)) > 0;)
                {
                    patience.CancelAfter(Silence);
                    hash.AppendData(buffer, 0, read);
                    await to.WriteAsync(buffer.AsMemory(0, read), ct).ConfigureAwait(false);
                    done += read;
                    var percent = (int)Math.Min(100, done * 100 / Math.Max(1, release.Size));
                    if (percent != shown) progress.Report(shown = percent);
                }
                if (done != release.Size) throw new InvalidDataException();
            }
            if (!Convert.ToHexString(hash.GetHashAndReset()).Equals(release.Sha256, StringComparison.OrdinalIgnoreCase)) throw new InvalidDataException();
            return file;
        }
        catch
        {
            Clean();
            throw;
        }
    }

    /// <summary>Toglie il file già usato o rimasto a metà. Se è ancora in uso, ci riprova il prossimo controllo.</summary>
    void Clean()
    {
        try { File.Delete(Path.Combine(folder, FileName)); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
    }

    static HttpRequestMessage Get(string url) => new(HttpMethod.Get, url) { Headers = { { "User-Agent", "FindAndFile" } } }; // GitHub lo pretende
}

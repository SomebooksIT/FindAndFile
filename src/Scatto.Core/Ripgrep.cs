using System.ComponentModel;
using System.Diagnostics;
using System.Text;

namespace Scatto.Core;

/// <param name="CloudRoots">Cartelle in cui non entrare mai, nemmeno con <paramref name="IncludeAll"/>.</param>
/// <param name="IncludeAll">Anche i file nascosti, binari e ignorati da git.</param>
public sealed record ScanRequest(IReadOnlyList<ContentTerm> Terms, string Folder, IReadOnlyList<string> CloudRoots, bool IncludeAll);

public enum ScanOutcome
{
    Complete, SomeUnreadable, LimitReached,
    /// <summary>rg.exe non si è avviato, o si è interrotto da solo.</summary>
    NotStarted,
}

/// <param name="found">Riceve ogni percorso completo, da un altro thread.</param>
public delegate Task<ScanOutcome> ScanText(ScanRequest request, Action<string> found, CancellationToken ct);

/// <summary>Cerca nel testo dei file con rg.exe, distribuito insieme all'app.</summary>
public static class Ripgrep
{
    public const int MaxResults = 100_000;
    internal static readonly string Executable = Path.Combine(AppContext.BaseDirectory, "rg.exe");

    public static Task<ScanOutcome> SearchAsync(ScanRequest request, Action<string> found, CancellationToken ct) =>
        SearchAsync(request, found, Executable, MaxResults, ct);

    internal static async Task<ScanOutcome> SearchAsync(ScanRequest request, Action<string> found, string executable, int max, CancellationToken ct)
    {
        if (CloudFolders.IsInside(request.Folder, request.CloudRoots) || CloudFolders.IsSynchronised(request.Folder))
            throw new ArgumentException("Leggere questa cartella scaricherebbe i file solo online.", nameof(request));

        // Un programma non può partire da una cartella con un percorso molto lungo: parte dalla radice del disco.
        var root = Path.GetPathRoot(request.Folder)!;
        var start = Path.GetRelativePath(root, request.Folder);

        // Il termine più lungo di solito è il più raro: gli altri si cercano solo nei file già trovati.
        var terms = request.Terms.Select(t => t.Text).OrderByDescending(t => t.Length).ToArray();
        string[] options =
        [
            "--no-config", "--color", "never", "--no-messages", "-l", "-i", "-F",
            .. request.IncludeAll ? ["-uuu"] : Array.Empty<string>(),
            // --iglob e non -g: con maiuscole diverse -g lascerebbe entrare rg.exe nella cartella cloud.
            .. request.CloudRoots.Where(cloud => CloudFolders.IsInside(cloud, [request.Folder]))
                .SelectMany(cloud => new[] { "--iglob", "!/" + EscapeGlob(Path.GetRelativePath(root, cloud)) }),
        ];

        var (unreadable, failed) = (false, false);
        var count = 0;
        try
        {
            var candidates = new List<string>();
            var complete = await RunAsync(terms[0], [start], terms.Length == 1 ? Found : AddCandidate);
            for (var i = 1; complete && i < terms.Length; i++)
            {
                var files = candidates;
                candidates = [];
                foreach (var group in Groups(files))
                    if (complete) complete = await RunAsync(terms[i], group, i == terms.Length - 1 ? Found : AddCandidate);
            }
            return failed ? ScanOutcome.NotStarted : !complete ? ScanOutcome.LimitReached : unreadable ? ScanOutcome.SomeUnreadable : ScanOutcome.Complete;

            bool AddCandidate(string file) { candidates.Add(file); return true; }
        }
        catch (Win32Exception) { return ScanOutcome.NotStarted; }

        bool Found(string file)
        {
            found(Path.Combine(root, file.StartsWith(@".\") ? file[2..] : file));
            return ++count < max;
        }

        // Falso se chi riceve i risultati ne ha abbastanza.
        async Task<bool> RunAsync(string term, IEnumerable<string> where, Func<string, bool> receive)
        {
            ct.ThrowIfCancellationRequested();
            using var process = Process.Start(new ProcessStartInfo(executable, [.. options, "-e", term, "--", .. where])
            {
                WorkingDirectory = root, UseShellExecute = false, CreateNoWindow = true,
                RedirectStandardOutput = true, StandardOutputEncoding = Encoding.UTF8,
            })!;
            // Dentro Cancel(), quindi anche se subito dopo l'app si chiude.
            using var kill = ct.Register(() => Stop(process));
            try
            {
                try { process.PriorityClass = ProcessPriorityClass.BelowNormal; }
                catch (Exception e) when (e is InvalidOperationException or Win32Exception) { } // già finito
                while (await process.StandardOutput.ReadLineAsync(ct).ConfigureAwait(false) is { } file)
                    if (!receive(file)) return false;
                await process.WaitForExitAsync(ct).ConfigureAwait(false);
                ct.ThrowIfCancellationRequested();
                const int someErrors = 2; // capita anche con risultati validi, per esempio con un file bloccato
                unreadable |= process.ExitCode == someErrors;
                failed |= process.ExitCode is < 0 or > someErrors; // interrotto, per esempio dall'antivirus
                return !failed;
            }
            finally
            {
                if (!process.HasExited)
                {
                    Stop(process);
                    await process.WaitForExitAsync(CancellationToken.None).ConfigureAwait(false);
                }
            }
        }
    }

    static void Stop(Process process)
    {
        try { process.Kill(); }
        catch (Exception e) when (e is InvalidOperationException or Win32Exception) { } // già finito
    }

    /// <summary>Una riga di comando di Windows non può superare 32.767 caratteri.</summary>
    static IEnumerable<List<string>> Groups(List<string> files)
    {
        const int maxLength = 28_000, quotesAndSpace = 3;
        var group = new List<string>();
        var length = 0;
        foreach (var file in files)
        {
            if (group.Count > 0 && length + file.Length + quotesAndSpace > maxLength)
            {
                yield return group;
                (group, length) = ([], 0);
            }
            group.Add(file);
            length += file.Length + quotesAndSpace;
        }
        if (group.Count > 0) yield return group;
    }

    static string EscapeGlob(string path)
    {
        var glob = new StringBuilder();
        foreach (var c in path.Replace('\\', '/')) glob.Append(c is '[' or ']' or '{' or '}' ? "\\" : "").Append(c);
        return glob.ToString();
    }
}

using System.IO.Enumeration;

namespace Scatto.Core;

/// <summary>I file di una cartella cloud che non sono su questo PC. Contarli non li scarica.</summary>
/// <param name="All">Tutti i file trovati nelle cartelle cloud, anche quelli presenti sul PC.</param>
public sealed record OnlineOnly(int Files, long Bytes, int All)
{
    /// <summary>Conta anche dentro le cartelle, e nelle cartelle cloud contenute in quelle date.</summary>
    public static OnlineOnly Count(IReadOnlyList<string> paths, IReadOnlyList<string> cloudRoots, CancellationToken ct)
    {
        var (files, bytes, all) = (0, 0L, 0);
        foreach (var path in paths)
        {
            var inside = CloudFolders.IsInside(path, cloudRoots);
            if (File.Exists(path))
            {
                if (inside) all++;
                if (inside && FolderReader.FromPath(path) is { IsCloudOnly: true } file) (files, bytes) = (files + 1, bytes + file.Size);
                continue;
            }
            foreach (var folder in inside ? [path] : cloudRoots.Where(root => CloudFolders.IsInside(root, [path])))
                foreach (var size in Sizes(folder))
                {
                    ct.ThrowIfCancellationRequested();
                    all++;
                    if (size >= 0) (files, bytes) = (files + 1, bytes + size);
                }
        }
        return new(files, bytes, all);
    }

    /// <summary>La dimensione dei file solo online, -1 per gli altri.</summary>
    static IEnumerable<long> Sizes(string folder) => !Directory.Exists(folder) ? [] :
        new FileSystemEnumerable<long>(folder, (ref FileSystemEntry e) => Entry.IsOnlineOnly(e.Attributes) ? e.Length : -1,
            new EnumerationOptions { RecurseSubdirectories = true, IgnoreInaccessible = true, AttributesToSkip = 0 })
        { ShouldRecursePredicate = FolderReader.IsNotLink, ShouldIncludePredicate = (ref FileSystemEntry e) => !e.IsDirectory };

    public string SizeText => new Entry("", "", false, Bytes, default, default).SizeText;
}

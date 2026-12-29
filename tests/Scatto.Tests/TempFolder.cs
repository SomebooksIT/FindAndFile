namespace Scatto.Tests;

/// <summary>Cartella temporanea eliminata a fine test.</summary>
sealed class TempFolder : IDisposable
{
    readonly List<string> junctions = [];
    public string Path { get; } = Directory.CreateTempSubdirectory("scatto-test-").FullName;

    public string File(string relative, int size = 0)
    {
        var file = System.IO.Path.Combine(Path, relative);
        Directory.CreateDirectory(System.IO.Path.GetDirectoryName(file)!);
        System.IO.File.WriteAllBytes(file, new byte[size]);
        return file;
    }

    public string Text(string relative, string content)
    {
        var file = File(relative);
        System.IO.File.WriteAllText(file, content);
        return file;
    }

    public string Folder(string relative) => Directory.CreateDirectory(System.IO.Path.Combine(Path, relative)).FullName;

    /// <summary>Una giunzione non richiede privilegi, a differenza di un collegamento simbolico.</summary>
    public string Junction(string relative, string target)
    {
        var link = System.IO.Path.Combine(Path, relative);
        using var process = System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("cmd.exe")
        {
            ArgumentList = { "/c", "mklink", "/J", link, target }, CreateNoWindow = true, RedirectStandardOutput = true,
        })!;
        process.WaitForExit();
        Assert.IsTrue(Directory.Exists(link), "giunzione non creata");
        junctions.Add(link);
        return link;
    }

    public void Dispose()
    {
        // L'eliminazione ricorsiva di .NET fallisce sulle giunzioni: si tolgono prima, senza toccarne la destinazione.
        foreach (var link in junctions) Directory.Delete(link);
        for (var attempt = 1; ; attempt++)
        {
            try { Directory.Delete(Path, recursive: true); return; }
            catch (IOException) when (attempt < 20) { Thread.Sleep(50); } // un processo appena terminato può trattenerla ancora un attimo
        }
    }
}

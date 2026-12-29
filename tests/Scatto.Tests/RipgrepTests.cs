using System.Diagnostics;
using Scatto.Core;

namespace Scatto.Tests;

/// <summary>Con il vero rg.exe. Uno alla volta, perché un test controlla che non restino processi.</summary>
[TestClass, DoNotParallelize]
public class RipgrepTests
{
    static async Task<(string[] Files, ScanOutcome Outcome)> Scan(TempFolder folder, string text, bool includeAll = false, params string[] cloud)
    {
        var found = new List<string>();
        var request = new ScanRequest(ContentQuery.Parse(text), folder.Path, cloud, includeAll);
        var outcome = await Ripgrep.SearchAsync(request, file => { lock (found) found.Add(file); }, default);
        return ([.. found.Select(f => Path.GetRelativePath(folder.Path, f)).Order(StringComparer.Ordinal)], outcome);
    }

    [TestMethod]
    public async Task FindsAllTheWordsInAnyOrder()
    {
        using var folder = new TempFolder();
        folder.Text("a.txt", "beta gamma\r\n\r\nqui c'è ALFA");
        folder.Text("b.txt", "solo alfa");
        var (files, outcome) = await Scan(folder, "alfa beta");
        CollectionAssert.AreEqual(new[] { "a.txt" }, files);
        Assert.AreEqual(ScanOutcome.Complete, outcome);
    }

    [TestMethod]
    public async Task PhraseIsTakenAsItIs()
    {
        using var folder = new TempFolder();
        folder.Text("si.txt", "il Codice Fiscale è");
        folder.Text("no.txt", "fiscale codice");
        CollectionAssert.AreEqual(new[] { "si.txt" }, (await Scan(folder, "\"codice fiscale\"")).Files);
    }

    [TestMethod]
    public async Task TextNeverBecomesAnOptionOrAPattern()
    {
        using var folder = new TempFolder();
        folder.Text("opzione.txt", "usa --files qui");
        folder.Text("altro.txt", "abc \"");
        CollectionAssert.AreEqual(new[] { "opzione.txt" }, (await Scan(folder, "--files")).Files);
        Assert.IsEmpty((await Scan(folder, "a.c")).Files);
    }

    [TestMethod]
    public async Task HiddenIgnoredAndBinaryFilesAreSkippedUnlessIncluded()
    {
        using var folder = new TempFolder();
        folder.Folder(".git");
        folder.Text(".gitignore", "*.log");
        folder.Text("a.txt", "alfa");
        folder.Text("ignorato.log", "alfa");
        folder.Text(@".nascosta\x.txt", "alfa");
        folder.Text("dati.bin", "\0\0alfa");
        CollectionAssert.AreEqual(new[] { "a.txt" }, (await Scan(folder, "alfa")).Files);
        CollectionAssert.AreEqual(new[] { @".nascosta\x.txt", "a.txt", "dati.bin", "ignorato.log" }, (await Scan(folder, "alfa", includeAll: true)).Files);
    }

    /// <summary>Il file è bloccato: se rg.exe provasse ad aprirlo, l'esito sarebbe SomeUnreadable. Su OneDrive lo scaricherebbe.</summary>
    [TestMethod, DataRow(false), DataRow(true)]
    public async Task NeverEntersACloudFolder(bool includeAll)
    {
        using var folder = new TempFolder();
        folder.Text("fuori.txt", "alfa beta");
        var online = folder.Text(@"sotto\Cloud [a] {b}\c.txt", "alfa beta");
        using var locked = File.Open(online, FileMode.Open, FileAccess.ReadWrite, FileShare.None);
        var (files, outcome) = await Scan(folder, "alfa beta", includeAll, Path.Combine(folder.Path, @"SOTTO\cloud [A] {b}"));
        CollectionAssert.AreEqual(new[] { "fuori.txt" }, files);
        Assert.AreEqual(ScanOutcome.Complete, outcome);

        Assert.AreEqual(ScanOutcome.SomeUnreadable, (await Scan(folder, "alfa beta", includeAll)).Outcome, "senza esclusione il blocco si deve vedere");
    }

    [TestMethod]
    public async Task AccentsWithDifferentCaseDoNotOpenACloudFolder()
    {
        using var folder = new TempFolder();
        folder.Text("fuori.txt", "alfa");
        using var locked = File.Open(folder.Text(@"OneDrive - Società\c.txt", "alfa"), FileMode.Open, FileAccess.ReadWrite, FileShare.None);
        string[] roots = [.. CloudFolders.WithRealPaths([Path.Combine(folder.Path, "ONEDRIVE - SOCIETÀ")])];
        var (files, outcome) = await Scan(folder, "alfa", false, roots);
        CollectionAssert.AreEqual(new[] { "fuori.txt" }, files);
        Assert.AreEqual(ScanOutcome.Complete, outcome);
    }

    [TestMethod]
    public async Task AFolderWithALongPathIsSearched()
    {
        using var folder = new TempFolder();
        var deep = Path.Combine(folder.Path, new string('l', 100), new string('m', 100), new string('n', 100));
        folder.Text(Path.GetRelativePath(folder.Path, Path.Combine(deep, "a.txt")), "alfa beta");
        folder.Text(Path.GetRelativePath(folder.Path, Path.Combine(deep, "cloud", "b.txt")), "alfa beta");
        var found = new List<string>();
        var outcome = await Ripgrep.SearchAsync(new(ContentQuery.Parse("alfa beta"), deep, [Path.Combine(deep, "Cloud")], false), found.Add, default);
        CollectionAssert.AreEqual(new[] { Path.Combine(deep, "a.txt") }, found);
        Assert.AreEqual(ScanOutcome.Complete, outcome);
    }

    [TestMethod]
    public async Task AProgramThatDiesIsNotACompleteSearch()
    {
        using var folder = new TempFolder();
        var dies = Path.Combine(Environment.SystemDirectory, "choice.exe"); // con questi argomenti esce subito con 255
        Assert.AreEqual(ScanOutcome.NotStarted, await Ripgrep.SearchAsync(new(ContentQuery.Parse("alfa"), folder.Path, [], false), _ => { }, dies, 4, default));
    }

    [TestMethod]
    public async Task RefusesToStartInsideACloudFolder()
    {
        using var folder = new TempFolder();
        await Assert.ThrowsExactlyAsync<ArgumentException>(() => Scan(folder, "alfa", false, folder.Path.ToUpperInvariant()));
        await Assert.ThrowsExactlyAsync<ArgumentException>(() => Scan(folder, "alfa", false, Path.GetDirectoryName(folder.Path)!));
    }

    [TestMethod]
    public async Task ALockedFileDoesNotStopTheSearch()
    {
        using var folder = new TempFolder();
        folder.Text("a.txt", "alfa");
        using var locked = File.Open(folder.Text("b.txt", "alfa"), FileMode.Open, FileAccess.ReadWrite, FileShare.None);
        var (files, outcome) = await Scan(folder, "alfa");
        CollectionAssert.AreEqual(new[] { "a.txt" }, files);
        Assert.AreEqual(ScanOutcome.SomeUnreadable, outcome);
    }

    [TestMethod]
    public async Task JunctionsAreNotFollowed()
    {
        using var other = new TempFolder();
        using var folder = new TempFolder();
        other.Text("a.txt", "alfa");
        folder.Junction("collegamento", other.Path);
        Assert.IsEmpty((await Scan(folder, "alfa", includeAll: true)).Files);
    }

    [TestMethod]
    public async Task LongPathsAreSearched()
    {
        using var folder = new TempFolder();
        var relative = Path.Combine(new string('l', 100), new string('m', 100), new string('n', 100), "lungo.txt");
        folder.Text(relative, "alfa beta");
        CollectionAssert.AreEqual(new[] { relative }, (await Scan(folder, "alfa beta")).Files);
    }

    [TestMethod]
    public async Task ManyCandidatesAreAllChecked()
    {
        using var folder = new TempFolder();
        for (var i = 0; i < 1500; i++) folder.Text($"{i:0000} {new string('à', 55)}.txt", i % 3 == 0 ? "parolalunga" : "parolalunga beta");
        Assert.HasCount(1000, (await Scan(folder, "beta parolalunga")).Files);
    }

    [TestMethod]
    public async Task PersonalConfigurationIsIgnored()
    {
        using var folder = new TempFolder();
        folder.Text(@"sotto\sotto\a.txt", "alfa");
        Environment.SetEnvironmentVariable("RIPGREP_CONFIG_PATH", folder.Text("conf", "--max-depth=1"));
        try { Assert.HasCount(1, (await Scan(folder, "alfa")).Files); }
        finally { Environment.SetEnvironmentVariable("RIPGREP_CONFIG_PATH", null); }
    }

    [TestMethod]
    public async Task StopsAtTheLimit()
    {
        using var folder = new TempFolder();
        for (var i = 0; i < 10; i++) folder.Text($"{i}.txt", "alfa");
        var count = 0;
        var outcome = await Ripgrep.SearchAsync(new(ContentQuery.Parse("alfa"), folder.Path, [], false), _ => count++, Ripgrep.Executable, 4, default);
        Assert.AreEqual(4, count);
        Assert.AreEqual(ScanOutcome.LimitReached, outcome);
    }

    [TestMethod]
    public async Task MissingProgramIsReported()
    {
        using var folder = new TempFolder();
        var outcome = await Ripgrep.SearchAsync(new(ContentQuery.Parse("alfa"), folder.Path, [], false), _ => { }, Path.Combine(folder.Path, "rg.exe"), 4, default);
        Assert.AreEqual(ScanOutcome.NotStarted, outcome);
    }

    [TestMethod]
    public async Task CancellingEndsTheProcess()
    {
        using var cancel = new CancellationTokenSource();
        var scan = Ripgrep.SearchAsync(new(ContentQuery.Parse("\"zq xj kv\""), @"C:\Windows", [], true), _ => { }, cancel.Token);
        var watch = Stopwatch.StartNew();
        while (Running() == 0 && watch.ElapsedMilliseconds < 5000) await Task.Delay(10);
        Assert.AreEqual(1, Running());
        watch.Restart();
        cancel.Cancel();
        await Assert.ThrowsAsync<OperationCanceledException>(() => scan);
        while (Running() > 0 && watch.ElapsedMilliseconds < 500) await Task.Delay(10); // Windows lo toglie dall'elenco poco dopo la fine
        Assert.AreEqual(0, Running());

        static int Running() => Process.GetProcessesByName("rg").Count(p => { try { return p.MainModule?.FileName == Ripgrep.Executable; } catch { return false; } });
    }

    [TestMethod]
    public async Task AgreesWithADirectReading()
    {
        var root = AppContext.BaseDirectory;
        while (!File.Exists(Path.Combine(root, "Scatto.slnx"))) root = Path.GetDirectoryName(root)!;
        var source = Path.Combine(root, "src");
        var all = Directory.EnumerateFiles(source, "*", SearchOption.AllDirectories)
            .Where(f => !f.Contains(@"\bin\") && !f.Contains(@"\obj\") && Path.GetExtension(f) != ".ico").ToArray();
        foreach (var word in new[] { "everything", "summary", "async" })
        {
            var found = new List<string>();
            await Ripgrep.SearchAsync(new(ContentQuery.Parse(word), source, [], false), f => { lock (found) found.Add(f); }, default);
            var expected = all.Where(f => File.ReadAllText(f).Contains(word, StringComparison.OrdinalIgnoreCase)).ToArray();
            Assert.IsNotEmpty(expected);
            CollectionAssert.AreEquivalent(expected, found, word);
        }
    }
}

[TestClass]
public class CloudFoldersTests
{
    [TestMethod]
    public void RealPathFollowsJunctions()
    {
        using var target = new TempFolder();
        using var folder = new TempFolder();
        var inside = target.Folder("dentro");
        var link = folder.Junction("collegamento", target.Path);
        Assert.AreEqual(CloudFolders.RealPath(inside), CloudFolders.RealPath(Path.Combine(link, "dentro")));
        Assert.AreEqual(inside, CloudFolders.RealPath(inside), ignoreCase: true);
        Assert.AreEqual(@"C:\", CloudFolders.RealPath(@"C:\"));
        Assert.ThrowsExactly<DirectoryNotFoundException>(() => CloudFolders.RealPath(Path.Combine(folder.Path, "manca")));
    }

    [TestMethod]
    public void InsideIgnoresCaseAndSimilarNames()
    {
        Assert.IsTrue(CloudFolders.IsInside(@"C:\onedrive\x", [@"C:\OneDrive"]));
        Assert.IsTrue(CloudFolders.IsInside(@"C:\OneDrive", [@"C:\OneDrive\"]));
        Assert.IsFalse(CloudFolders.IsInside(@"C:\OneDriveVecchio", [@"C:\OneDrive"]));
        Assert.IsFalse(CloudFolders.IsInside(@"C:\", [@"C:\OneDrive"]));
    }

    [TestMethod, TestCategory("Live")]
    public void OneDriveIsRecognised()
    {
        if (Environment.GetEnvironmentVariable("OneDrive") is not { Length: > 0 } folder || !Directory.Exists(folder)) { Assert.Inconclusive("OneDrive non c'è"); return; }
        var roots = CloudFolders.Roots(@"C:\");
        Assert.IsTrue(CloudFolders.IsInside(folder, roots));
        Assert.HasCount(roots.Count, roots.Distinct());
        Assert.IsTrue(CloudFolders.IsSynchronised(folder));
        Assert.IsFalse(CloudFolders.IsSynchronised(Path.GetTempPath()));
    }
}

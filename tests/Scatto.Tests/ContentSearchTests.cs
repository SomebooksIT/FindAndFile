using Scatto.Core;

namespace Scatto.Tests;

[TestClass]
public class ContentSearchTests
{
    sealed class Updates : List<ContentUpdate>, IProgress<ContentUpdate>
    {
        public void Report(ContentUpdate value) => Add(value);
        public string[] Names => [.. this[^1].Items.Select(e => e.Name)];
        public string Coverage => this[^1].Coverage;
    }

    /// <summary>I due motori finti: il test decide che cosa trovano e legge che cosa è stato chiesto.</summary>
    sealed class Engines
    {
        public string[] Indexed = [], Scanned = [], Cloud = [];
        public IndexStatus Status = IndexStatus.Ok;
        public bool Truncated;
        public ScanOutcome Outcome = ScanOutcome.Complete;
        public List<string?> IndexCalls { get; } = [];
        public List<ScanRequest> ScanCalls { get; } = [];
        public TaskCompletionSource? Hold;
        public (SortColumn, bool) Order = (SortColumn.Name, false);

        public async Task<Updates> Run(string folder, string text = "alfa", bool everywhere = false, bool includeAll = false, Updates? updates = null, CancellationToken ct = default)
        {
            updates ??= [];
            var search = new ContentSearch(
                (_, where, _) => { IndexCalls.Add(where); return Task.FromResult(new IndexResult(Indexed, Status, Truncated)); },
                async (request, found, token) =>
                {
                    ScanCalls.Add(request);
                    foreach (var file in Scanned) found(file);
                    if (Hold is not null) await Hold.Task.WaitAsync(token);
                    return Outcome;
                },
                _ => Cloud);
            await search.RunAsync(new(text, folder, everywhere, includeAll, () => Order), updates, ct);
            return updates;
        }
    }

    [TestMethod]
    public async Task EverywhereUsesOnlyTheIndex()
    {
        using var folder = new TempFolder();
        var engines = new Engines { Indexed = [folder.File("a.js")] };
        var updates = await engines.Run(folder.Path, everywhere: true);
        CollectionAssert.AreEqual(new[] { "a.js" }, updates.Names);
        CollectionAssert.AreEqual(new string?[] { null }, engines.IndexCalls);
        Assert.IsEmpty(engines.ScanCalls);
        Assert.AreEqual("Cercato nei documenti indicizzati da Windows. Non cercati: posizioni non indicizzate, file solo online e gran parte di codice e note. " +
            "Per quelli apri la cartella e scegli «Questa cartella».", updates.Coverage);
        Assert.IsFalse(updates[^1].CanIncludeAll);
    }

    [TestMethod]
    public async Task SameFileFromBothEnginesAppearsOnce()
    {
        using var folder = new TempFolder();
        var file = folder.File("Relazione.rtf");
        var updates = await new Engines { Indexed = [file.ToUpperInvariant()], Scanned = [file] }.Run(folder.Path);
        Assert.HasCount(1, updates[^1].Items);
        Assert.AreEqual("Cercato nei file di testo e nei documenti indicizzati. Esclusi: binari, nascosti e ignorati da git.", updates.Coverage);
        Assert.IsTrue(updates[^1].CanIncludeAll);
        Assert.IsNull(updates[^1].Problem);
    }

    [TestMethod]
    public async Task FromTheIndexAFolderTakesOnlyDocuments()
    {
        using var folder = new TempFolder();
        string[] indexed = [folder.File("x.PDF"), folder.File(@"node_modules\x.js"), folder.File(@"Cloud\y.js")];
        var cloud = new[] { Path.Combine(folder.Path, "cloud") };
        CollectionAssert.AreEqual(new[] { "x.PDF", "y.js" }, (await new Engines { Indexed = indexed, Cloud = cloud }.Run(folder.Path)).Names);
        CollectionAssert.AreEqual(new[] { "x.js", "x.PDF", "y.js" }, (await new Engines { Indexed = indexed, Cloud = cloud }.Run(folder.Path, includeAll: true)).Names);
    }

    [TestMethod]
    public async Task IncludingAllIsSaid()
    {
        using var folder = new TempFolder();
        var engines = new Engines();
        var updates = await engines.Run(folder.Path, includeAll: true);
        Assert.IsTrue(engines.ScanCalls[0].IncludeAll);
        Assert.AreEqual("Cercato in tutti i file della cartella e nei documenti indicizzati.", updates.Coverage);
        Assert.IsFalse(updates[^1].CanIncludeAll);
    }

    [TestMethod]
    public async Task InsideACloudFolderTheTextIsNeverRead()
    {
        using var cloud = new TempFolder();
        using var folder = new TempFolder();
        cloud.Folder("sotto");
        var link = folder.Junction("collegamento", cloud.Path);
        foreach (var active in new[] { cloud.Path, Path.Combine(link, "sotto"), cloud.Path.ToUpperInvariant() })
        {
            var engines = new Engines { Cloud = [cloud.Path], Indexed = [cloud.File("a.md")] };
            var updates = await engines.Run(active, includeAll: true);
            Assert.IsEmpty(engines.ScanCalls, active);
            CollectionAssert.AreEqual(new[] { "a.md" }, updates.Names);
            Assert.AreEqual("Cartella cloud: cercato solo nei documenti indicizzati da Windows. I file solo online non sono cercati.", updates.Coverage);
            Assert.IsFalse(updates[^1].CanIncludeAll);
        }
    }

    [TestMethod]
    public async Task CloudSubfoldersAreExcludedAndSaid()
    {
        using var folder = new TempFolder();
        var engines = new Engines { Cloud = [folder.Folder("OneDrive"), @"D:\altrove"] };
        var updates = await engines.Run(folder.Path);
        CollectionAssert.AreEqual(engines.Cloud, engines.ScanCalls[0].CloudRoots.ToArray());
        StringAssert.EndsWith(updates.Coverage, " Nelle sottocartelle cloud ho usato solo l'indice: i file solo online non sono cercati.");
    }

    [TestMethod]
    [DataRow(IndexStatus.OnlySymbols), DataRow(IndexStatus.Unavailable), DataRow(IndexStatus.NothingIndexed)]
    public async Task CloudSubfoldersWithoutTheIndexWereNotSearched(IndexStatus status)
    {
        using var folder = new TempFolder();
        var coverage = (await new Engines { Cloud = [folder.Folder("OneDrive")], Status = status }.Run(folder.Path)).Coverage;
        StringAssert.Contains(coverage, "Le sottocartelle cloud non sono state cercate.");
        Assert.DoesNotContain("ho usato solo l'indice", coverage);
    }

    [TestMethod]
    public async Task WhenOneEngineFailsTheOtherAnswers()
    {
        using var folder = new TempFolder();
        var noIndex = await new Engines { Status = IndexStatus.Unavailable, Scanned = [folder.File("a.txt"), folder.File("b.txt")] }.Run(folder.Path);
        Assert.HasCount(2, noIndex[^1].Items);
        Assert.AreEqual("L'indice di Windows non risponde: PDF e file Office non sono cercati.", noIndex[^1].Problem);
        Assert.AreEqual("Cercato nei file di testo. Esclusi: binari, nascosti e ignorati da git.", noIndex.Coverage);

        var noScan = await new Engines { Outcome = ScanOutcome.NotStarted, Indexed = [folder.File("a.pdf")] }.Run(folder.Path);
        Assert.HasCount(1, noScan[^1].Items);
        Assert.AreEqual("rg.exe non si avvia o si è interrotto: ho cercato solo nei documenti indicizzati.", noScan[^1].Problem);
        Assert.AreEqual("Cercato solo nei documenti indicizzati da Windows.", noScan.Coverage);
        Assert.IsFalse(noScan[^1].CanIncludeAll);

        var nothing = await new Engines { Outcome = ScanOutcome.NotStarted, Status = IndexStatus.Unavailable }.Run(folder.Path);
        Assert.AreEqual("Non ho potuto cercare.", nothing.Coverage);
        Assert.AreEqual("Non ho potuto cercare.", (await new Engines { Status = IndexStatus.Unavailable }.Run(folder.Path, everywhere: true)).Coverage);
    }

    [TestMethod]
    [DataRow(IndexStatus.NothingIndexed, false, ScanOutcome.Complete, "Cercato nei file di testo. Esclusi: binari, nascosti e ignorati da git. Windows non ha documenti indicizzati qui: PDF e file Office non sono cercati.")]
    [DataRow(IndexStatus.OnlySymbols, false, ScanOutcome.Complete, "Cercato nei file di testo. Esclusi: binari, nascosti e ignorati da git. L'indice di Windows non cerca simboli: PDF e file Office non sono cercati.")]
    [DataRow(IndexStatus.Ok, true, ScanOutcome.LimitReached, "Cercato nei file di testo e nei documenti indicizzati. Esclusi: binari, nascosti e ignorati da git. Dall'indice ho preso solo i primi 5.000 file. Mi sono fermato a 100.000 file.")]
    [DataRow(IndexStatus.Ok, false, ScanOutcome.SomeUnreadable, "Cercato nei file di testo e nei documenti indicizzati. Esclusi: binari, nascosti e ignorati da git. Alcuni file non sono leggibili e sono stati saltati.")]
    public async Task WhatWasNotSearchedIsSaid(IndexStatus status, bool truncated, ScanOutcome outcome, string expected)
    {
        using var folder = new TempFolder();
        Assert.AreEqual(expected, (await new Engines { Status = status, Truncated = truncated, Outcome = outcome }.Run(folder.Path)).Coverage);
    }

    [TestMethod]
    public async Task SymbolsEverywhereAreNotSearched()
    {
        using var folder = new TempFolder();
        const string expected = "Non ho cercato: l'indice di Windows non cerca simboli. Per i file di testo apri la cartella e scegli «Questa cartella».";
        Assert.AreEqual(expected, (await new Engines { Status = IndexStatus.OnlySymbols }.Run(folder.Path, everywhere: true)).Coverage);
    }

    [TestMethod]
    public async Task FilesThatVanishedAreLeftOut()
    {
        using var folder = new TempFolder();
        var updates = await new Engines { Indexed = [Path.Combine(folder.Path, "sparito.pdf"), folder.File("a.pdf"), folder.Folder("cartella.pdf")] }.Run(folder.Path);
        CollectionAssert.AreEqual(new[] { "a.pdf" }, updates.Names);
    }

    [TestMethod]
    public async Task PartialResultsArriveInTheCurrentOrder()
    {
        using var folder = new TempFolder();
        var engines = new Engines { Scanned = [folder.File("b.txt", 1), folder.File("a.txt", 2)], Hold = new() };
        var updates = new Updates();
        var run = engines.Run(folder.Path, updates: updates);
        while (updates.Count < 2) await Task.Delay(20);

        Assert.IsEmpty(updates[0].Items);
        Assert.AreEqual("Cerco nel contenuto…", updates[0].Coverage);
        CollectionAssert.AreEqual(new[] { "a.txt", "b.txt" }, updates.Names);
        Assert.IsFalse(updates[^1].Final);

        await Task.Delay(600);
        Assert.HasCount(2, updates, "senza novità non si aggiorna");
        engines.Order = (SortColumn.Size, false);
        engines.Hold.SetResult();
        await run;
        CollectionAssert.AreEqual(new[] { "b.txt", "a.txt" }, updates.Names);
        Assert.IsTrue(updates[^1].Final);
    }

    [TestMethod]
    public async Task NothingArrivesAfterCancelling()
    {
        using var folder = new TempFolder();
        using var cancel = new CancellationTokenSource();
        var engines = new Engines { Scanned = [folder.File("a.txt")], Hold = new() };
        var updates = new Updates();
        var run = engines.Run(folder.Path, updates: updates, ct: cancel.Token);
        while (updates.Count < 2) await Task.Delay(20);
        cancel.Cancel();
        await Assert.ThrowsAsync<OperationCanceledException>(() => run);
        await Task.Delay(300);
        Assert.HasCount(2, updates);
    }

    [TestMethod]
    public async Task EmptyTextAsksNothing()
    {
        using var folder = new TempFolder();
        var engines = new Engines();
        var updates = await engines.Run(folder.Path, "\"\"");
        Assert.HasCount(1, updates);
        Assert.IsTrue(updates[0].Final);
        Assert.IsEmpty(engines.IndexCalls);
        Assert.IsEmpty(engines.ScanCalls);
    }

    [TestMethod]
    public async Task MissingFolderIsAnError()
    {
        using var folder = new TempFolder();
        await Assert.ThrowsAsync<DirectoryNotFoundException>(() => new Engines().Run(Path.Combine(folder.Path, "manca")));
    }

    [TestMethod]
    public async Task EntryFromAPathIsTheSameAsInItsFolder()
    {
        using var folder = new TempFolder();
        var file = folder.File("a.txt", 7);
        File.SetAttributes(file, FileAttributes.Hidden | FileAttributes.Offline);
        Assert.AreEqual((await FolderReader.ReadAsync(folder.Path, true, default))[0], FolderReader.FromPath(file));
        Assert.IsNull(FolderReader.FromPath(folder.Path));
        Assert.IsNull(FolderReader.FromPath(file + "x"));
    }
}

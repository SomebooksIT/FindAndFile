using Scatto.Core;

namespace Scatto.Tests;

/// <summary>Il pannello durante una ricerca nel contenuto; il motore finto si ferma dove decide il test.</summary>
[TestClass]
public class ContentPaneTests
{
    readonly TempFolder folder = new();
    readonly List<ScanRequest> scans = [];
    readonly List<CancellationToken> tokens = [];
    string[] scanned = [];
    IndexStatus indexStatus = IndexStatus.Ok;
    TaskCompletionSource? hold;
    Pane pane = null!;

    [TestInitialize]
    public async Task Start()
    {
        folder.File("b.txt", 1);
        folder.File("a.txt", 2);
        folder.Folder("sotto");
        scanned = [Path.Combine(folder.Path, "b.txt"), Path.Combine(folder.Path, "a.txt")];
        var names = new NameSearch((_, _, _, _, _) => Task.FromResult<EverythingResult?>(new(1, [new(@"C:\nome.txt", "nome.txt", false, 1, default, FileAttributes.Normal)])));
        var content = new ContentSearch(
            (_, _, _) => Task.FromResult(new IndexResult([], indexStatus)),
            async (request, found, ct) =>
            {
                scans.Add(request);
                tokens.Add(ct);
                foreach (var file in scanned) found(file);
                if (hold is not null) await hold.Task.WaitAsync(ct);
                return ScanOutcome.Complete;
            },
            _ => []);
        pane = new Pane(names, () => true, content: content);
        await pane.OpenAsync(folder.Path);
    }

    [TestCleanup]
    public void Stop() { pane.Dispose(); folder.Dispose(); }

    string[] Names => [.. pane.Items.Select(e => e.Name)];

    async Task<Task> StartHeldSearch()
    {
        hold = new();
        var search = pane.SearchContentAsync("alfa", everywhere: false);
        while (pane.Items.Count != 2 || !pane.IsSearching) await Task.Delay(20);
        return search;
    }

    [TestMethod]
    public async Task ResultsAndCoverageAreShownAndThenLeft()
    {
        indexStatus = IndexStatus.Unavailable;
        pane.SelectedPaths = [Path.Combine(folder.Path, "sotto")];
        await pane.SearchContentAsync("alfa", everywhere: false);
        CollectionAssert.AreEqual(new[] { "a.txt", "b.txt" }, Names);
        Assert.AreEqual(2, pane.Total);
        Assert.AreEqual(new ActiveSearch("alfa", false, Content: true), pane.Search);
        Assert.AreEqual("alfa", pane.SearchText);
        StringAssert.StartsWith(pane.Coverage, "Cercato nei file di testo.");
        Assert.IsTrue(pane.CanIncludeAll);
        StringAssert.StartsWith(pane.Notice, "L'indice di Windows non risponde");

        await pane.EndSearchAsync();
        CollectionAssert.AreEqual(new[] { "sotto", "a.txt", "b.txt" }, Names);
        CollectionAssert.AreEqual(new[] { Path.Combine(folder.Path, "sotto") }, pane.SelectedPaths.ToArray());
        Assert.IsNull(pane.Search);
        Assert.IsNull(pane.Coverage);
        Assert.IsNull(pane.Notice);
        Assert.IsFalse(pane.CanIncludeAll);
    }

    [TestMethod]
    [DataRow("nome"), DataRow("cartella"), DataRow("esc"), DataRow("chiusura")]
    public async Task AnythingElseStopsTheScan(string action)
    {
        var search = await StartHeldSearch();
        await (action switch
        {
            "nome" => pane.SearchAsync("x", true),
            "cartella" => pane.OpenAsync(Path.Combine(folder.Path, "sotto")),
            "esc" => pane.EndSearchAsync(),
            _ => Task.Run(pane.Dispose),
        });
        await search;
        Assert.IsTrue(tokens[0].IsCancellationRequested);
        if (action == "chiusura") return;
        Assert.IsNull(pane.Coverage);
        Assert.IsFalse(pane.IsBusy);
        CollectionAssert.AreEqual(action switch { "nome" => ["nome.txt"], "cartella" => [], _ => new[] { "sotto", "a.txt", "b.txt" } }, Names);
    }

    [TestMethod]
    public async Task SortingDoesNotRestartTheScan()
    {
        var search = await StartHeldSearch();
        await pane.SortByAsync(SortColumn.Size);
        CollectionAssert.AreEqual(new[] { "b.txt", "a.txt" }, Names);
        Assert.IsTrue(pane.IsBusy);
        hold!.SetResult();
        await search;
        CollectionAssert.AreEqual(new[] { "b.txt", "a.txt" }, Names);
        Assert.HasCount(1, scans);

        await pane.SortByAsync(SortColumn.Size);
        CollectionAssert.AreEqual(new[] { "a.txt", "b.txt" }, Names);
        Assert.HasCount(1, scans);
        Assert.IsNotNull(pane.Coverage);
    }

    [TestMethod]
    public async Task IncludeAllAndRefreshRepeatTheSameSearch()
    {
        await pane.SearchContentAsync("alfa", everywhere: false);
        await pane.IncludeAllAsync();
        Assert.IsTrue(scans[1].IncludeAll);
        Assert.IsFalse(pane.CanIncludeAll);
        await pane.IncludeAllAsync();
        Assert.HasCount(2, scans);
        await pane.RefreshAsync();
        Assert.IsTrue(scans[2].IncludeAll);
        Assert.AreEqual("alfa", scans[2].Terms.Single().Text);
    }

    [TestMethod]
    public async Task SelectionSurvivesTheNextUpdate()
    {
        var search = await StartHeldSearch();
        pane.SelectedPaths = [scanned[0]];
        hold!.SetResult();
        await search;
        CollectionAssert.AreEqual(new[] { scanned[0] }, pane.SelectedPaths.ToArray());
    }

    [TestMethod]
    public async Task EmptyTextEndsTheSearch()
    {
        await pane.SearchContentAsync("alfa", everywhere: false);
        await pane.SearchContentAsync("  ", everywhere: false);
        Assert.IsFalse(pane.IsSearching);
        Assert.HasCount(3, pane.Items);
    }

    [TestMethod]
    public async Task InterruptedSearchDoesNotSeemStillRunning()
    {
        var search = await StartHeldSearch();
        Assert.IsFalse(await pane.OpenAsync(Path.Combine(folder.Path, "manca")));
        await search;
        Assert.HasCount(2, pane.Items);
        Assert.AreEqual("Ricerca interrotta: i risultati sono parziali.", pane.Coverage);
        Assert.AreEqual("La cartella non esiste.", pane.Notice);
    }

    [TestMethod]
    public async Task FolderThatVanishedIsSaid()
    {
        await pane.OpenAsync(Path.Combine(folder.Path, "sotto"));
        pane.IsShown = false; // senza osservatore: la cartella sparisce senza che il pannello lo sappia
        Directory.Delete(Path.Combine(folder.Path, "sotto"));
        await pane.SearchContentAsync("alfa", everywhere: false);
        Assert.AreEqual("La cartella non esiste.", pane.Notice);
        Assert.IsEmpty(scans);
    }
}

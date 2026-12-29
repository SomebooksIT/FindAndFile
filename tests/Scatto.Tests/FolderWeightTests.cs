using Scatto.Core;

namespace Scatto.Tests;

/// <summary>Il peso delle cartelle nel pannello, con un calcolo finto che risponde a comando.</summary>
[TestClass]
public class FolderWeightTests
{
    readonly TempFolder temp = new();
    readonly List<(string Folder, TaskCompletionSource<IReadOnlyDictionary<string, long>> Answer, CancellationToken Token)> asked = [];
    readonly Pane pane;
    ReadFolder read = FolderReader.ReadAsync;

    public FolderWeightTests()
    {
        temp.Folder("a"); temp.Folder("b"); temp.File("c.txt", 5000);
        pane = new Pane(new NameSearch((_, _, _, _, _) => Task.FromResult<EverythingResult?>(new(0, []))), () => true, (path, hidden, ct) => read(path, hidden, ct), weigh: (folder, ct) =>
        {
            var answer = new TaskCompletionSource<IReadOnlyDictionary<string, long>>();
            ct.Register(() => answer.TrySetCanceled(ct));
            asked.Add((folder, answer, ct));
            return answer.Task;
        });
    }

    [TestCleanup] public void Cleanup() { pane.Dispose(); temp.Dispose(); }

    async Task Answer(params (string Name, long Size)[] sizes)
    {
        asked[^1].Answer.SetResult(sizes.ToDictionary(s => s.Name, s => s.Size, StringComparer.OrdinalIgnoreCase));
        await Until(() => sizes.All(s => pane.Items.Any(e => e.Name == s.Name && e.Size == s.Size)));
    }

    static async Task Until(Func<bool> condition)
    {
        for (var i = 0; !condition(); i++)
        {
            Assert.IsLessThan(500, i, "attesa troppo lunga");
            await Task.Delay(10);
        }
    }

    string Names => string.Join(' ', pane.Items.Select(e => e.Name));
    long Size(string name) => pane.Items.Single(e => e.Name == name).Size;

    [TestMethod]
    public async Task TheFolderDoesNotWaitForTheWeights()
    {
        await pane.OpenAsync(temp.Path);

        Assert.AreEqual("a b c.txt", Names);
        Assert.IsFalse(pane.IsBusy);
        Assert.AreEqual(temp.Path, asked.Single().Folder);
        Assert.AreEqual("", pane.Items[0].SizeText);
    }

    [TestMethod]
    public async Task WeightsOrderTheFoldersAndKeepTheSelection()
    {
        await pane.OpenAsync(temp.Path);
        await pane.SortByAsync(SortColumn.Size);
        await pane.SortByAsync(SortColumn.Size);
        var selected = Path.Combine(temp.Path, "a");
        pane.SelectedPaths = [selected];
        await Answer(("a", 10), ("b", 20));

        Assert.AreEqual("b a c.txt", Names, "le cartelle restano prima dei file, anche se più leggere");
        CollectionAssert.AreEqual(new[] { selected }, pane.SelectedPaths.ToArray());
    }

    [TestMethod]
    public async Task AnAutomaticUpdateKeepsTheWeights()
    {
        await pane.OpenAsync(temp.Path);
        await Answer(("a", 10), ("b", 20));
        await Task.Delay(200); // l'osservatore parte dopo il caricamento
        temp.Folder("nuova");
        await Until(() => pane.Items.Any(e => e.Name == "nuova"));

        Assert.AreEqual(10, Size("a"));
        Assert.AreEqual(-1, Size("nuova"));
        Assert.HasCount(1, asked);
    }

    /// <summary>In una cartella che cambia di continuo i pesi devono arrivare lo stesso.</summary>
    [TestMethod]
    public async Task AnAutomaticUpdateDoesNotRestartTheCount()
    {
        await pane.OpenAsync(temp.Path);
        await Task.Delay(200); // l'osservatore parte dopo il caricamento
        temp.Folder("nuova");
        await Until(() => pane.Items.Any(e => e.Name == "nuova"));

        Assert.HasCount(1, asked);
        await Answer(("a", 10), ("nuova", 3));
    }

    [TestMethod]
    public async Task RefreshCountsAgain()
    {
        await pane.OpenAsync(temp.Path);
        await Answer(("a", 10));
        await pane.RefreshAsync();

        Assert.HasCount(2, asked);
        Assert.AreEqual(10, Size("a"), "il peso vecchio resta finché arriva il nuovo");
        await Answer(("a", 30));
    }

    [TestMethod]
    public async Task AnotherFolderStopsTheCount()
    {
        await pane.OpenAsync(temp.Path);
        await pane.OpenAsync(Path.Combine(temp.Path, "b"));

        Assert.IsTrue(asked[0].Token.IsCancellationRequested);
        Assert.HasCount(2, asked);
    }

    [TestMethod]
    public async Task WeightsDoNotFollowToAnotherFolder()
    {
        temp.Folder(@"b\a");
        await pane.OpenAsync(temp.Path);
        await Answer(("a", 10));
        await pane.OpenAsync(Path.Combine(temp.Path, "b"));

        Assert.AreEqual(-1, Size("a"));
    }

    [TestMethod]
    public async Task ReopeningTheSameFolderCountsAgain()
    {
        await pane.OpenAsync(temp.Path);
        await Answer(("a", 10));
        await pane.OpenAsync(temp.Path);

        Assert.HasCount(2, asked);
        await Answer(("a", 30));
    }

    [TestMethod]
    public async Task AFailedRefreshDoesNotLoseTheCount()
    {
        await pane.OpenAsync(temp.Path);
        read = (_, _, _) => throw new UnauthorizedAccessException();
        await pane.RefreshAsync();

        Assert.HasCount(2, asked);
        await Answer(("a", 10));
    }

    /// <summary>Cartella lenta, ricerca, Esc: la cartella poi non si apre e si resta in quella di prima.</summary>
    [TestMethod]
    public async Task AFolderThatDoesNotOpenAfterASearchDoesNotLoseTheCount()
    {
        await pane.OpenAsync(temp.Path);
        var slow = new TaskCompletionSource<IReadOnlyList<Entry>>();
        read = (_, _, _) => slow.Task;
        var opening = pane.OpenAsync(Path.Combine(temp.Path, "b"));
        await pane.SearchAsync("x", true);
        slow.SetException(new UnauthorizedAccessException());
        await opening;
        await pane.EndSearchAsync();

        Assert.AreEqual(temp.Path, pane.Folder);
        Assert.HasCount(2, asked);
        await Answer(("a", 10));
    }

    [TestMethod]
    public async Task ASearchStopsTheCountAndItsEndResumesIt()
    {
        await pane.OpenAsync(temp.Path);
        await pane.SearchAsync("x", true);
        Assert.IsTrue(asked.Single().Token.IsCancellationRequested);

        await pane.EndSearchAsync();
        Assert.HasCount(2, asked);
        await Answer(("a", 10));
    }

    [TestMethod]
    public async Task KnownWeightsSurviveASearch()
    {
        await pane.OpenAsync(temp.Path);
        await Answer(("a", 10));
        await pane.SearchAsync("x", true);
        await pane.EndSearchAsync();

        Assert.HasCount(1, asked);
        Assert.AreEqual(10, Size("a"));
    }

    [TestMethod]
    public async Task AFailedCountLeavesTheColumnEmpty()
    {
        await pane.OpenAsync(temp.Path);
        asked[0].Answer.SetException(new InvalidDataException());
        await Task.Delay(50);

        Assert.AreEqual("", pane.Items[0].SizeText);
        Assert.IsNull(pane.Notice);
    }

    [TestMethod]
    public async Task ClosingStopsTheCount()
    {
        await pane.OpenAsync(temp.Path);
        pane.Dispose();
        Assert.IsTrue(asked[0].Token.IsCancellationRequested);
    }
}

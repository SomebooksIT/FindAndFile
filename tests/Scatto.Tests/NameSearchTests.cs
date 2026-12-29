using Scatto.Core;

namespace Scatto.Tests;

[TestClass]
public class NameSearchTests
{
    /// <summary>Registra gli aggiornamenti subito e in ordine, a differenza di Progress&lt;T&gt;.</summary>
    sealed class Updates : List<SearchUpdate>, IProgress<SearchUpdate>
    {
        public void Report(SearchUpdate value) => Add(value);
        public string[] Names => [.. this[^1].Items.Select(e => e.Name).Order(StringComparer.Ordinal)];
    }

    sealed class FakeEverything(Func<string, int, EverythingResult?> answer)
    {
        public List<(string Text, int Max)> Sent { get; } = [];
        public Task<EverythingResult?> Query(string text, int max, SortColumn sort, bool descending, CancellationToken ct)
        {
            Sent.Add((text, max));
            return Task.FromResult(answer(text, max));
        }
    }

    static Entry Item(string name) => new(@"C:\" + name, name, false, 1, default, FileAttributes.Normal);
    static EverythingResult Result(int total, int count) => new(total, [.. Enumerable.Range(0, count).Select(i => Item($"{i}"))]);

    static async Task<Updates> Run(FakeEverything everything, string text, string folder = @"C:\", bool everywhere = true)
    {
        var updates = new Updates();
        await new NameSearch(everything.Query).RunAsync(new(text, folder, everywhere, SortColumn.Name, false), updates, default);
        return updates;
    }

    [TestMethod]
    [DataRow(true, @"C:\R&D (è)", "a|b", "a|b")]
    [DataRow(false, @"C:\R&D (è)", "a|b", "\"C:\\R&D (è)\\\" <a|b>")]
    [DataRow(false, @"C:\", "x", "\"C:\\\" <x>")]
    public async Task ScopeKeepsTheUsersAlternativesTogether(bool everywhere, string folder, string text, string expected)
    {
        var everything = new FakeEverything((_, _) => Result(1, 1));
        await Run(everything, text, folder, everywhere);
        Assert.AreEqual(expected, everything.Sent[0].Text);
    }

    [TestMethod]
    public async Task FirstResultsComeBeforeTheFullList()
    {
        var everything = new FakeEverything((_, max) => Result(5000, Math.Min(max, 5000)));
        var updates = await Run(everything, "x");

        CollectionAssert.AreEqual(new[] { 200, 100_000 }, everything.Sent.Select(s => s.Max).ToArray());
        CollectionAssert.AreEqual(new[] { 200, 5000 }, updates.Select(u => u.Items.Count).ToArray());
        CollectionAssert.AreEqual(new[] { false, true }, updates.Select(u => u.Final).ToArray());
    }

    [TestMethod]
    public async Task ShortListsNeedOneRequest()
    {
        var everything = new FakeEverything((_, _) => Result(200, 200));
        var updates = await Run(everything, "x");

        Assert.HasCount(1, everything.Sent);
        Assert.IsTrue(updates.Single().Final);
    }

    [TestMethod]
    [DataRow("")]
    [DataRow("   ")]
    public async Task BlankTextSearchesNothing(string text)
    {
        var everything = new FakeEverything((_, _) => Result(1, 1));
        Assert.IsEmpty(await Run(everything, text));
        Assert.IsEmpty(everything.Sent);
    }

    [TestMethod]
    public async Task WithoutEverythingScansTheActiveFolderForAllWords()
    {
        using var temp = new TempFolder();
        using var outside = new TempFolder();
        outside.File("fattura 2026 oltre.pdf");
        temp.File(@"anno\Fattura 2026.pdf"); temp.File("fattura 2025.pdf"); temp.File("2026.txt");
        temp.Junction("giunzione", outside.Path);

        var updates = await Run(new FakeEverything((_, _) => null), "2026 fattura", temp.Path);

        CollectionAssert.AreEqual(new[] { "Fattura 2026.pdf" }, updates.Names);
        Assert.AreEqual(SearchSource.FolderScan, updates[^1].Source);
        Assert.AreEqual(1, updates[^1].Total);
        Assert.IsTrue(updates[^1].Final);
    }

    [TestMethod]
    public async Task ReturnsToEverythingWhenItIsBack()
    {
        using var temp = new TempFolder();
        var running = false;
        var everything = new FakeEverything((_, _) => running ? Result(1, 1) : null);

        Assert.AreEqual(SearchSource.FolderScan, (await Run(everything, "x", temp.Path))[^1].Source);
        running = true;
        Assert.AreEqual(SearchSource.Everything, (await Run(everything, "x", temp.Path))[^1].Source);
    }

    [TestMethod]
    public async Task FolderThatEverythingDoesNotIndexIsScanned()
    {
        using var temp = new TempFolder();
        temp.File("fattura.pdf");

        var updates = await Run(new FakeEverything((_, _) => Result(0, 0)), "fattura", temp.Path, everywhere: false);

        Assert.AreEqual(SearchSource.UnindexedScan, updates[^1].Source);
        CollectionAssert.AreEqual(new[] { "fattura.pdf" }, updates.Names);
    }

    [TestMethod]
    public async Task IndexedFolderWithoutMatchesIsNotScanned()
    {
        using var temp = new TempFolder();
        temp.File("x.pdf");
        var everything = new FakeEverything((text, _) => text.Contains('<') ? Result(0, 0) : Result(1, 1));

        var updates = await Run(everything, "x", temp.Path, everywhere: false);

        Assert.AreEqual(SearchSource.Everything, updates.Single().Source);
        Assert.IsEmpty(updates.Single().Items);
    }

    [TestMethod]
    public async Task ScanCanBeCancelled()
    {
        using var temp = new TempFolder();
        using var cancel = new CancellationTokenSource();
        cancel.Cancel();
        await Assert.ThrowsAsync<OperationCanceledException>(() => new NameSearch(new FakeEverything((_, _) => null).Query)
            .RunAsync(new("x", temp.Path, true, SortColumn.Name, false), new Updates(), cancel.Token));
    }
}

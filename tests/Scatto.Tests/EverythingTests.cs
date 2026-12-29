using System.Text;
using Scatto.Core;

namespace Scatto.Tests;

[TestClass]
public class EverythingTests
{
    static readonly DateTime Date = new(2026, 12, 28, 10, 0, 0, DateTimeKind.Local);

    /// <summary>Una risposta di Everything con un solo elemento, nel formato descritto nel piano.</summary>
    static byte[] Buffer(string path, long size, int attributes, int flags, int total)
    {
        var stream = new MemoryStream();
        var writer = new BinaryWriter(stream);
        foreach (var header in new[] { total, 1, 0, 0x154, 1, flags, 28 }) writer.Write(header);
        writer.Write(path.Length);
        writer.Write(Encoding.Unicode.GetBytes(path + "\0"));
        writer.Write(size);
        writer.Write(Date.ToFileTime());
        writer.Write(attributes);
        return stream.ToArray();
    }

    [TestMethod]
    public void QueryHasSevenNumbersThenTheText()
    {
        var query = EverythingClient.BuildQuery(1, 7, 200, 1, "fatture");

        Assert.HasCount(28 + 2 * ("fatture".Length + 1), query);
        CollectionAssert.AreEqual(new[] { 1, 7, 0, 0, 200, 0x154, 1 },
            Enumerable.Range(0, 7).Select(i => BitConverter.ToInt32(query, i * 4)).ToArray());
    }

    [TestMethod]
    public void ParsesFile()
    {
        var result = EverythingClient.Parse(Buffer(@"C:\à\x.pdf", 5, 0x20, 0, 900));

        Assert.AreEqual(900, result.Total);
        Assert.AreEqual(new Entry(@"C:\à\x.pdf", "x.pdf", false, 5, Date, FileAttributes.Archive), result.Items.Single());
    }

    [TestMethod]
    [DataRow(@"C:\à", 1, "à")]
    [DataRow(@"C:", 2, "C:")]
    public void ParsesFoldersAndDrives(string path, int flag, string name)
    {
        var entry = EverythingClient.Parse(Buffer(path, 0, 0x10, flag, 1)).Items.Single();

        Assert.IsTrue(entry.IsFolder);
        Assert.AreEqual(name, entry.Name);
        Assert.AreEqual("", entry.SizeText);
    }

    [TestMethod]
    public void EmptyAnswerHasNoItems() => Assert.IsEmpty(EverythingClient.Parse(new byte[20]).Items);

    [TestMethod]
    public void TruncatedAnswerIsRejected()
    {
        var full = Buffer(@"C:\x.pdf", 5, 0x20, 0, 1);
        foreach (var length in new[] { 0, 10, 24, 35, full.Length - 1 })
            Assert.ThrowsExactly<InvalidDataException>(() => EverythingClient.Parse(full.AsSpan(0, length)));
    }
}

/// <summary>Contro l'Everything in esecuzione. Senza, non danno un esito.</summary>
[TestClass, TestCategory("Live"), DoNotParallelize]
public class EverythingLiveTests
{
    static EverythingClient client = null!;

    [ClassInitialize] public static void Start(TestContext _) => client = new EverythingClient();
    [ClassCleanup] public static void Stop() => client.Dispose();

    static async Task<EverythingResult> Query(string text, int max, SortColumn sort = SortColumn.Name, bool descending = false)
    {
        var result = await client.QueryAsync(text, max, sort, descending, default);
        if (result is null) Assert.Inconclusive("Everything non è in esecuzione");
        return result!;
    }

    [TestMethod]
    public async Task FolderSizesMatchTheDisk()
    {
        const string folder = @"C:\Program Files\dotnet";
        await Query("dotnet", 1);
        var sizes = await client.FolderSizesAsync(folder, default);
        var onDisk = new DirectoryInfo(folder).GetDirectories().ToDictionary(d => d.Name, d => d.EnumerateFiles("*", SearchOption.AllDirectories).Sum(f => f.Length));

        Assert.IsNotEmpty(sizes);
        foreach (var (name, size) in sizes) Assert.AreEqual(onDisk[name], size, name);
    }

    /// <summary>I file solo online non occupano il disco: vanno tolti tutti, e solo quelli.</summary>
    [TestMethod]
    public async Task LargestFilesLeaveOutOnlyThoseOnline()
    {
        const int onlineOnly = 0x400000;
        var shown = await Query(Pane.LargestFiles, 100_000, SortColumn.Size, true);
        var all = await Query("file: size:>100mb", 100_000, SortColumn.Size, true);
        CollectionAssert.AreEquivalent(all.Items.Where(e => ((int)e.Attributes & onlineOnly) == 0).Select(e => e.Path).ToArray(), shown.Items.Select(e => e.Path).ToArray());
        Assert.IsTrue(shown.Items.All(e => !e.IsFolder && e.Size > 100 << 20));
    }

    [TestMethod]
    public async Task RespectsTheMaximum()
    {
        var result = await Query("readme", 200);
        Assert.IsLessThanOrEqualTo(200, result.Items.Count);
        Assert.IsGreaterThanOrEqualTo(result.Items.Count, result.Total);
    }

    [TestMethod]
    public async Task OverlappingQueriesGetTheirOwnAnswer()
    {
        var dll = Query("ext:dll", 50);
        var txt = Query("ext:txt", 50);
        Assert.IsTrue((await dll).Items.All(e => e.Extension.Equals(".dll", StringComparison.OrdinalIgnoreCase)));
        Assert.IsTrue((await txt).Items.All(e => e.Extension.Equals(".txt", StringComparison.OrdinalIgnoreCase)));
        Assert.IsNotEmpty((await dll).Items);
    }

    [TestMethod]
    public async Task CancelledQueryStopsAndTheNextOneWorks()
    {
        await Query("readme", 1);
        using var cancel = new CancellationTokenSource();
        var slow = client.QueryAsync("e", 100_000, SortColumn.Type, false, cancel.Token);
        cancel.CancelAfter(5);
        await Assert.ThrowsAsync<OperationCanceledException>(() => slow);
        Assert.IsNotEmpty((await Query("readme", 5)).Items);
    }

    [TestMethod]
    public async Task ResultsAreSortedAsRequested()
    {
        var bySize = (await Query("file: ext:dll", 300, SortColumn.Size, true)).Items.Select(e => e.Size).ToArray();
        CollectionAssert.AreEqual(bySize.OrderDescending().ToArray(), bySize);
        var byDate = (await Query("file: ext:dll", 300, SortColumn.Modified)).Items.Select(e => e.Modified).ToArray();
        CollectionAssert.AreEqual(byDate.Order().ToArray(), byDate);
        var byType = (await Query("file: readme", 300, SortColumn.Type)).Items.Select(e => e.Extension.ToLowerInvariant()).Distinct().ToArray();
        CollectionAssert.AreEqual(byType.Order(StringComparer.Ordinal).ToArray(), byType);
    }
}

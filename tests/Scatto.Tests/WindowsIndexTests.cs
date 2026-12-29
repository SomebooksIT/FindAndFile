using Scatto.Core;

namespace Scatto.Tests;

[TestClass]
public class WindowsIndexTests
{
    [TestMethod]
    public void QueryAsksForAllTheTerms() =>
        Assert.AreEqual("SELECT TOP 5001 System.ItemUrl FROM SystemIndex WHERE SCOPE='file:' " +
            "AND CONTAINS(System.Search.Contents,'\"fattura*\" AND \"codice fiscale\"')",
            WindowsIndex.Sql([new("fattura", false), new("codice fiscale", true)], null, 5001));

    [TestMethod]
    public void ApostrophesAreEscaped()
    {
        StringAssert.Contains(WindowsIndex.Sql([new("dell'anno", false)], @"C:\L'Aquila\x", 1), "SCOPE='file:C:/L''Aquila/x'");
        StringAssert.Contains(WindowsIndex.Sql([new("dell'anno", false)], null, 1), "\"dell''anno*\"");
    }

    [TestMethod]
    public async Task SymbolsAloneAreNotSearched()
    {
        Assert.AreEqual(IndexStatus.OnlySymbols, (await WindowsIndex.SearchAsync([new("&&", false)], null, default)).Status);
        Assert.AreEqual(IndexStatus.OnlySymbols, (await WindowsIndex.SearchAsync([new("fattura", false), new("&&", false)], null, default)).Status);
    }

    [TestMethod]
    public async Task CancelledSearchStops() =>
        await Assert.ThrowsAsync<OperationCanceledException>(() => WindowsIndex.SearchAsync([new("fattura", false)], null, new CancellationToken(true)));
}

/// <summary>Contro l'indice di Windows vero. Se non risponde, non danno un esito.</summary>
[TestClass, TestCategory("Live"), DoNotParallelize]
public class WindowsIndexLiveTests
{
    static async Task<IndexResult> Search(string word, string? folder = null)
    {
        var result = await WindowsIndex.SearchAsync([new(word, false)], folder, default);
        if (result.Status == IndexStatus.Unavailable) Assert.Inconclusive("L'indice di Windows non risponde");
        return result;
    }

    [TestMethod]
    public async Task ReturnsRealPaths()
    {
        var result = await Search("documento");
        Assert.AreEqual(IndexStatus.Ok, result.Status);
        Assert.IsTrue(result.Paths.All(p => Path.IsPathFullyQualified(p) && !p.Contains('/')));
        if (result.Paths.Count > 0) Assert.IsTrue(result.Paths.Any(File.Exists), "nessun percorso esiste sul disco");
    }

    [TestMethod]
    public async Task FolderOutsideTheIndexIsRecognised() =>
        Assert.AreEqual(IndexStatus.NothingIndexed, (await Search("documento", @"C:\Windows\System32")).Status);

    [TestMethod]
    public async Task LongAnswersAreCut()
    {
        var result = await Search("di");
        Assert.IsLessThanOrEqualTo(WindowsIndex.MaxResults, result.Paths.Count);
        Assert.AreEqual(result.Paths.Count == WindowsIndex.MaxResults, result.Truncated);
    }
}

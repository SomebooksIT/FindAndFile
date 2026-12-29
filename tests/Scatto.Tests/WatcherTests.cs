using Scatto.Core;

namespace Scatto.Tests;

[TestClass]
public class WatcherTests
{
    static async Task Eventually(Func<bool> condition, string message)
    {
        for (var i = 0; i < 60 && !condition(); i++) await Task.Delay(50);
        Assert.IsTrue(condition(), message);
    }

    static Pane NewPane() => new(new NameSearch((_, _, _, _, _) => Task.FromResult<EverythingResult?>(new(1, [
        new Entry(@"C:\trovato.txt", "trovato.txt", false, 1, default, FileAttributes.Normal)]))), () => true);

    [TestMethod]
    public async Task ManyChangesBecomeFewNotifications()
    {
        using var temp = new TempFolder();
        var calls = 0;
        using (new FolderWatcher(temp.Path, () => Interlocked.Increment(ref calls)))
        {
            for (var i = 0; i < 50; i++) temp.File($"{i}.txt");
            await Task.Delay(1000);
        }
        Assert.IsInRange(1, 3, calls);

        var before = calls;
        temp.File("dopo.txt");
        await Task.Delay(500);
        Assert.AreEqual(before, calls);
    }

    [TestMethod]
    public void NearestExistingClimbsToTheFirstSurvivor()
    {
        using var temp = new TempFolder();
        var a = temp.Folder("a");
        Assert.AreEqual(a, FolderWatcher.NearestExisting(Path.Combine(a, "b", "c")));

        var used = DriveInfo.GetDrives().Select(d => d.Name[0]).ToHashSet();
        var free = "ZYXWVUTSRQP".First(c => !used.Contains(c));
        Assert.IsNull(FolderWatcher.NearestExisting($@"{free}:\a\b"));
    }

    [TestMethod]
    public async Task NewFileAppearsAndTheSelectionStays()
    {
        using var temp = new TempFolder();
        var first = temp.File("a.txt");
        using var pane = NewPane();
        await pane.OpenAsync(temp.Path);
        pane.SelectedPaths = [first];
        await Task.Delay(200); // l'osservatore parte dopo il caricamento
        temp.File("b.txt");

        await Eventually(() => pane.Items.Count == 2, "il file nuovo non compare");
        CollectionAssert.AreEqual(new[] { first }, pane.SelectedPaths.ToArray());
    }

    [TestMethod]
    public async Task DeletedFolderOpensTheOneAbove()
    {
        using var temp = new TempFolder();
        var a = temp.Folder("a");
        using var pane = NewPane();
        await pane.OpenAsync(a);
        await Task.Delay(200);
        Directory.Delete(a);

        await Eventually(() => pane.Folder == temp.Path, "il pannello è rimasto sulla cartella eliminata");
        await Eventually(() => pane.Notice == "La cartella non esiste più. Ho aperto quella superiore.", $"avviso: {pane.Notice}");
    }

    [TestMethod]
    public async Task ChangesDuringASearchShowWhenItEnds()
    {
        using var temp = new TempFolder();
        temp.File("a.txt");
        using var pane = NewPane();
        await pane.OpenAsync(temp.Path);
        await Task.Delay(200);
        await pane.SearchAsync("x", true);
        temp.File("b.txt");
        await Task.Delay(600);
        Assert.AreEqual("trovato.txt", pane.Items.Single().Name);

        await pane.EndSearchAsync();
        await Eventually(() => pane.Items.Count == 2, "la cartella non è aggiornata dopo la ricerca");
    }
}

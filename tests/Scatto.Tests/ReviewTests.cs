using System.Diagnostics;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;
using Scatto.Core;

namespace Scatto.Tests;

/// <summary>Difetti trovati dalla revisione della tappa 1.</summary>
[TestClass]
public class ReviewTests
{
    readonly TempFolder temp = new();
    [TestCleanup] public void Cleanup() => temp.Dispose();

    static Task<EverythingResult?> OneResult(string text, int max, SortColumn sort, bool descending, CancellationToken ct) =>
        Task.FromResult<EverythingResult?>(new(1, [new Entry(@"C:\x.txt", "x.txt", false, 1, default, FileAttributes.Normal)]));

    /// <summary>Legge le cartelle solo quando il test lo permette.</summary>
    sealed class GatedReader
    {
        public TaskCompletionSource Gate = new();
        public async Task<IReadOnlyList<Entry>> Read(string path, bool hidden, CancellationToken ct)
        {
            await Gate.Task.WaitAsync(ct);
            return await FolderReader.ReadAsync(path, hidden, ct);
        }
        public void Open() => Gate.TrySetResult();
        public void Close() => Gate = new();
    }

    static async Task Eventually(Func<bool> condition, string message)
    {
        for (var i = 0; i < 40 && !condition(); i++) await Task.Delay(50);
        Assert.IsTrue(condition(), message);
    }

    [TestMethod]
    public async Task SearchDuringTheFirstLoadDoesNotLoseTheFolder()
    {
        temp.File("a.txt");
        var reader = new GatedReader();
        using var pane = new Pane(new NameSearch(OneResult), () => true, reader.Read);
        _ = pane.OpenAsync(temp.Path);
        await pane.SearchAsync("x", true);
        reader.Open();
        await pane.EndSearchAsync();

        await Eventually(() => pane.Folder == temp.Path && pane.Items.Count == 1, $"cartella '{pane.Folder}', {pane.Items.Count} elementi");
    }

    [TestMethod]
    public async Task SortingWhileAnotherFolderLoadsKeepsTheNavigation()
    {
        var b = temp.Folder("b"); temp.File(@"b\1.txt", 10); temp.File(@"b\2.txt", 5);
        var reader = new GatedReader(); reader.Open();
        using var pane = new Pane(new NameSearch(OneResult), () => true, reader.Read);
        await pane.OpenAsync(temp.Path);
        reader.Close();
        var opening = pane.OpenAsync(b);
        await pane.SortByAsync(SortColumn.Size);
        reader.Open();
        await opening;

        Assert.AreEqual(b, pane.Folder);
        CollectionAssert.AreEqual(new[] { "2.txt", "1.txt" }, pane.Items.Select(e => e.Name).ToArray());
    }

    [TestMethod]
    public async Task SearchDuringARefreshDoesNotLoseTheChange()
    {
        temp.File("a.txt");
        var reader = new GatedReader(); reader.Open();
        using var pane = new Pane(new NameSearch(OneResult), () => true, reader.Read);
        await pane.OpenAsync(temp.Path);
        reader.Close();
        temp.File("b.txt");
        _ = pane.RefreshAsync();
        await pane.SearchAsync("x", true);
        reader.Open();
        await Task.Delay(400);
        await pane.EndSearchAsync();

        await Eventually(() => pane.Items.Count == 2, $"{pane.Items.Count} elementi");
    }

    [TestMethod]
    public async Task InvalidDateDoesNotHideTheFolder()
    {
        var file = temp.File("strano.txt");
        using (var handle = File.OpenHandle(file, FileMode.Open, FileAccess.ReadWrite))
        {
            var tooFar = long.MaxValue;
            Assert.IsTrue(SetFileTime(handle, 0, 0, ref tooFar), "data non impostata");
        }
        var entry = (await FolderReader.ReadAsync(temp.Path, true, default)).Single();
        Assert.AreEqual("strano.txt", entry.Name);
        Assert.AreEqual("", entry.DateText(DateTime.Now));
    }

    [TestMethod]
    public async Task BrokenAnswerFromEverythingIsExplained()
    {
        using var pane = new Pane(new NameSearch((_, _, _, _, _) => throw new InvalidDataException()), () => true);
        await pane.OpenAsync(temp.Path);
        await pane.SearchAsync("x", true);
        Assert.IsNotNull(pane.Notice);
    }

    [TestMethod]
    public async Task SessionLockedForAMomentIsNotLost()
    {
        var file = Path.Combine(temp.Path, "session.json");
        Session.Save(file, new([new(@"C:\", @"C:\", true, false)], 0, [@"C:\mio"]));
        var locked = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.None);
        var loading = Task.Run(() => Session.Load(file));
        await Task.Delay(150);
        locked.Dispose();
        Assert.AreEqual(@"C:\mio", (await loading).Favorites.Single());
    }

    [TestMethod]
    public async Task SupersededOpenReportsItWasNotApplied()
    {
        var reader = new GatedReader();
        using var pane = new Pane(new NameSearch(OneResult), () => true, reader.Read);
        var slow = pane.OpenAsync(temp.Folder("lenta"));
        var wanted = pane.OpenAsync(temp.Path);
        reader.Open();
        Assert.IsFalse(await slow);
        Assert.IsTrue(await wanted);
        Assert.IsFalse(await pane.OpenAsync(@"Z:\manca"));
    }

    [TestMethod]
    public async Task HiddenPaneLetsParentFoldersBeRenamedAndCatchesUpLater()
    {
        var parent = temp.Folder("x"); temp.File(@"x\src\a.txt");
        using var pane = new Pane(new NameSearch(OneResult), () => true);
        await pane.OpenAsync(Path.Combine(parent, "src"));
        await Task.Delay(200);
        pane.IsShown = false;
        Directory.Move(parent, parent + "2");
        Directory.Move(parent + "2", parent);
        temp.File(@"x\src\b.txt");
        await Task.Delay(400);
        Assert.HasCount(1, pane.Items);

        pane.IsShown = true;
        await Eventually(() => pane.Items.Count == 2, "la cartella non è stata riletta");
        await Task.Delay(200);
        temp.File(@"x\src\c.txt");
        await Eventually(() => pane.Items.Count == 3, "l'osservatore non è ripartito");
    }

    [TestMethod]
    public async Task KnowsWhetherResultsMatchTheLatestText()
    {
        var answer = new TaskCompletionSource<EverythingResult?>();
        using var pane = new Pane(new NameSearch((text, max, s, d, ct) => text == "lenta" ? answer.Task : OneResult(text, max, s, d, ct)), () => true);
        await pane.OpenAsync(temp.Path);
        await pane.SearchAsync("x", true);
        Assert.IsTrue(pane.HasCurrentResults);
        var slow = pane.SearchAsync("lenta", true);
        Assert.IsFalse(pane.HasCurrentResults);
        answer.SetResult(new(0, []));
        await slow;
        Assert.IsTrue(pane.HasCurrentResults);
    }

    [DllImport("kernel32.dll", SetLastError = true)]
    static extern bool SetFileTime(SafeFileHandle file, IntPtr created, IntPtr accessed, ref long written);
}

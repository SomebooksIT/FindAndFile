using System.Diagnostics;
using Scatto.Core;

namespace Scatto.Tests;

[TestClass]
public class PaneTests
{
    readonly TempFolder temp = new();
    readonly Dictionary<string, TaskCompletionSource<EverythingResult?>> answers = [];

    [TestCleanup] public void Cleanup() { pane?.Dispose(); temp.Dispose(); }

    Pane? pane;
    Pane NewPane(ReadFolder? read = null) => pane = new Pane(new NameSearch(Ask), () => true, read);

    // Ignora l'annullamento di proposito: simula una risposta già partita.
    Task<EverythingResult?> Ask(string text, int max, SortColumn sort, bool descending, CancellationToken ct) => Answer(text).Task;
    TaskCompletionSource<EverythingResult?> Answer(string text)
    {
        lock (answers) return answers.TryGetValue(text, out var a) ? a : answers[text] = new();
    }
    void Found(string text, params string[] paths) => Answer(text).SetResult(new(paths.Length,
        [.. paths.Select(p => new Entry(p, Path.GetFileName(p), Directory.Exists(p), 1, default, FileAttributes.Normal))]));

    [TestMethod]
    public async Task BackAndForwardFollowTheHistory()
    {
        var (a, b) = (temp.Folder("a"), temp.Folder("b"));
        var p = NewPane();
        await p.OpenAsync(a); await p.OpenAsync(b);
        Assert.IsTrue(p.CanGoBack);

        await p.BackAsync();
        Assert.AreEqual(a, p.Folder);
        await p.ForwardAsync();
        Assert.AreEqual(b, p.Folder);
        Assert.IsFalse(p.CanGoForward);
    }

    [TestMethod]
    public async Task GoingUpSelectsTheFolderJustLeft()
    {
        var a = temp.Folder("a"); temp.Folder("b");
        var p = NewPane();
        await p.OpenAsync(a);
        await p.UpAsync();

        Assert.AreEqual(temp.Path, p.Folder);
        CollectionAssert.AreEqual(new[] { a }, p.SelectedPaths.ToArray());
    }

    [TestMethod]
    public async Task RefreshKeepsTheSelectionThatStillExists()
    {
        var (keep, gone) = (temp.File("resta.txt"), temp.File("sparisce.txt"));
        var p = NewPane();
        await p.OpenAsync(temp.Path);
        p.SelectedPaths = [keep, gone];
        File.Delete(gone);
        await p.RefreshAsync();

        CollectionAssert.AreEqual(new[] { keep }, p.SelectedPaths.ToArray());
        Assert.HasCount(1, p.Items);
    }

    [TestMethod]
    public async Task LateAnswerNeverReplacesANewerOne()
    {
        var p = NewPane();
        await p.OpenAsync(temp.Path);
        var old = p.SearchAsync("fa", true);
        var recent = p.SearchAsync("fatture", true);
        Found("fatture", @"C:\fatture.pdf");
        await recent;
        Found("fa", @"C:\fa.pdf");
        await old;

        Assert.AreEqual("fatture.pdf", p.Items.Single().Name);
    }

    [TestMethod]
    public async Task EndingTheSearchRestoresFolderAndSelection()
    {
        var file = temp.File("a.txt");
        var p = NewPane();
        await p.OpenAsync(temp.Path);
        p.SelectedPaths = [file];
        Found("x", @"C:\x.pdf");
        await p.SearchAsync("x", true);
        Assert.IsTrue(p.IsSearching);

        await p.EndSearchAsync();

        Assert.IsFalse(p.IsSearching);
        Assert.AreEqual(temp.Path, p.Folder);
        Assert.AreEqual("a.txt", p.Items.Single().Name);
        CollectionAssert.AreEqual(new[] { file }, p.SelectedPaths.ToArray());
    }

    [TestMethod]
    public async Task UnreadableFolderExplainsAndStaysPut()
    {
        var a = temp.Folder("a");
        var p = NewPane((path, hidden, ct) => path == a
            ? Task.FromException<IReadOnlyList<Entry>>(new UnauthorizedAccessException())
            : FolderReader.ReadAsync(path, hidden, ct));
        await p.OpenAsync(temp.Path);
        await p.OpenAsync(a);

        Assert.AreEqual("Non hai il permesso di aprire questa cartella.", p.Notice);
        Assert.AreEqual(temp.Path, p.Folder);
        Assert.IsFalse(p.IsBusy);
        Assert.IsFalse(p.CanGoBack);
    }

    [TestMethod]
    public async Task ActivatingADeletedResultExplains()
    {
        var file = temp.File("a.txt");
        var p = NewPane();
        await p.OpenAsync(temp.Path);
        Found("a", file);
        await p.SearchAsync("a", true);
        File.Delete(file);

        Assert.IsFalse(await p.ActivateAsync(p.Items.Single()));
        Assert.AreEqual("Il file non esiste più.", p.Notice);
    }

    [TestMethod]
    public async Task RevealOpensTheContainingFolderWithTheFileSelected()
    {
        var file = temp.File(@"a\x.txt");
        var p = NewPane();
        await p.OpenAsync(temp.Path);
        Found("x", file);
        await p.SearchAsync("x", true);
        await p.RevealAsync(p.Items.Single());

        Assert.AreEqual(Path.GetDirectoryName(file), p.Folder);
        Assert.IsFalse(p.IsSearching);
        CollectionAssert.AreEqual(new[] { file }, p.SelectedPaths.ToArray());
    }

    [TestMethod]
    public async Task SaysWhenEverythingDoesNotAnswer()
    {
        temp.File("fattura.pdf");
        var p = NewPane();
        await p.OpenAsync(temp.Path);
        Answer("fattura").SetResult(null);
        await p.SearchAsync("fattura", true);

        Assert.AreEqual("Everything non risponde: cerco solo in questa cartella.", p.Notice);
        Assert.AreEqual("fattura.pdf", p.Items.Single().Name);
    }

    [TestMethod]
    public async Task SlowFolderDoesNotBlockAnotherOne()
    {
        var b = temp.Folder("b");
        var never = new TaskCompletionSource<IReadOnlyList<Entry>>();
        var p = NewPane((path, hidden, ct) => path == @"\\lento\x" ? never.Task : FolderReader.ReadAsync(path, hidden, ct));
        _ = p.OpenAsync(@"\\lento\x");
        Assert.IsTrue(p.IsBusy);

        await p.OpenAsync(b);
        Assert.AreEqual(b, p.Folder);
        Assert.IsFalse(p.IsBusy);
    }

    [TestMethod]
    public async Task SortingTheSameColumnTwiceReverses()
    {
        temp.File("a.txt", 1); temp.File("b.txt", 2);
        var p = NewPane();
        await p.OpenAsync(temp.Path);
        await p.SortByAsync(SortColumn.Size);
        Assert.AreEqual("a.txt", p.Items[0].Name);
        await p.SortByAsync(SortColumn.Size);
        Assert.AreEqual("b.txt", p.Items[0].Name);
    }

    [TestMethod]
    public async Task LargestFilesAreAskedBiggestFirst()
    {
        (string, SortColumn, bool)? asked = null;
        pane = new Pane(new NameSearch((text, _, sort, descending, _) =>
        {
            asked = (text, sort, descending);
            return Task.FromResult<EverythingResult?>(new(0, []));
        }), () => true);
        await pane.OpenAsync(temp.Path);
        await pane.FindLargestAsync();

        Assert.AreEqual((Pane.LargestFiles, SortColumn.Size, true), asked);
        Assert.IsTrue(pane.Search!.Everywhere);
    }

    /// <summary>L'ordine per dimensione è del pulsante, non dell'utente: finita quella ricerca torna il suo.</summary>
    [TestMethod]
    [DataRow("Esc")]
    [DataRow("altra cartella")]
    [DataRow("altra ricerca")]
    public async Task AfterTheLargestFilesTheOldOrderReturns(string way)
    {
        temp.File("a.txt", 1); temp.File("b.txt", 2);
        var other = temp.Folder("altra");
        var p = NewPane();
        await p.OpenAsync(temp.Path);
        Found(Pane.LargestFiles, @"C:\grande.iso");
        Found("size:>1gb", @"C:\grande.iso");
        Found("fattura", @"C:\fattura.pdf");
        await p.FindLargestAsync();
        await p.FindLargestAsync(); // un secondo clic non dimentica l'ordine di prima
        await p.SearchAsync("size:>1gb", true);
        Assert.AreEqual((SortColumn.Size, true), (p.Sort, p.Descending), "cambiare la soglia non cambia l'ordine");

        await (way switch { "Esc" => p.EndSearchAsync(), "altra cartella" => p.OpenAsync(other), _ => p.SearchAsync("fattura", true) });

        Assert.AreEqual((SortColumn.Name, false), (p.Sort, p.Descending));
        if (way == "Esc") CollectionAssert.AreEqual(new[] { "altra", "a.txt", "b.txt" }, p.Items.Select(e => e.Name).ToArray());
    }

    [TestMethod]
    public async Task AnOrderChosenAmongTheLargestFilesStays()
    {
        var p = NewPane();
        await p.OpenAsync(temp.Path);
        Found(Pane.LargestFiles, @"C:\grande.iso");
        await p.FindLargestAsync();
        await p.SortByAsync(SortColumn.Modified);
        await p.EndSearchAsync();
        Assert.AreEqual(SortColumn.Modified, p.Sort);
    }

    [TestMethod]
    public async Task LargestFilesSayThatEverythingIsNeeded()
    {
        var p = NewPane();
        await p.OpenAsync(temp.Path);
        Answer(Pane.LargestFiles).SetResult(null);
        await p.FindLargestAsync();
        Assert.AreEqual("Everything non risponde: aprilo e riprova per vedere i file più grandi.", p.Notice);
    }

    [TestMethod]
    public async Task FolderNamedLikeAVariableOpensLiterally()
    {
        var odd = temp.Folder("%userprofile%");
        var p = NewPane();
        await p.OpenAsync(temp.Path);
        await p.ActivateAsync(p.Items.Single());
        Assert.AreEqual(odd, p.Folder);
    }

    [TestMethod]
    public async Task TypedPathsAreUnderstood()
    {
        var file = temp.File(@"a\x.txt");
        var p = NewPane();
        await p.OpenTypedAsync($"\"{temp.Path}\\\"");
        Assert.AreEqual(temp.Path, p.Folder);
        await p.OpenTypedAsync(file); // un file: apre la sua cartella e lo seleziona
        Assert.AreEqual(Path.GetDirectoryName(file), p.Folder);
        CollectionAssert.AreEqual(new[] { file }, p.SelectedPaths.ToArray());
        await p.OpenTypedAsync("%SystemDrive%");
        Assert.AreEqual(Path.GetPathRoot(Environment.SystemDirectory), p.Folder);
        await p.OpenTypedAsync("documenti");
        Assert.AreEqual(@"Scrivi un percorso completo, per esempio C:\Documenti.", p.Notice);
    }
}

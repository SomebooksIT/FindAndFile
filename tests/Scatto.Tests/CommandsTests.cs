using Scatto.Core;

namespace Scatto.Tests;

[TestClass]
public class NamesTests
{
    static string? Error(string name, params string[] taken) => FileNames.Check(name, taken, null).Error;

    [TestMethod]
    [DataRow(""), DataRow("  "), DataRow("a/b"), DataRow("a\\b"), DataRow("a:b"), DataRow("a*"), DataRow("a?"), DataRow("\"a\""), DataRow("<a>"), DataRow("a|b"), DataRow("a\tb")]
    [DataRow("fine."), DataRow("."), DataRow(".."), DataRow("CON"), DataRow("nul.txt"), DataRow("Com1.a.b"), DataRow("LPT9")]
    public void ForbiddenNamesAreExplained(string name) => Assert.IsNotNull(Error(name));

    [TestMethod]
    [DataRow("a"), DataRow(".gitignore"), DataRow("è 2026 (1).tar.gz"), DataRow("CONTO"), DataRow("com10"), DataRow("日本.txt")]
    public void NormalNamesAreAccepted(string name) => Assert.IsNull(Error(name));

    [TestMethod]
    public void LongAndTakenNames()
    {
        Assert.IsNull(Error(new string('a', 255)));
        Assert.IsNotNull(Error(new string('a', 256)));
        StringAssert.Contains(Error("A.txt", "a.TXT"), "c'è già");
        Assert.IsNull(FileNames.Check("A.txt", ["a.txt"], current: "a.txt").Error);
    }

    [TestMethod]
    public void ChangingTheTypeIsWarned()
    {
        StringAssert.Contains(FileNames.Check("a.txt", [], "a.pdf").Warning, ".pdf");
        Assert.IsNull(FileNames.Check("b.PDF", [], "a.pdf").Warning);
        Assert.IsNull(FileNames.Check("b.x", [], "cartella.a", isFolder: true).Warning);
        Assert.AreEqual("a.txt", FileNames.Clean(" a.txt  "));
    }

    [TestMethod]
    public void NewNamesAreFree()
    {
        Assert.AreEqual("Nuova cartella", FileNames.Free("Nuova cartella", []));
        Assert.AreEqual("Nuova cartella (3)", FileNames.Free("Nuova cartella", ["nuova cartella", "Nuova cartella (2)"]));
        Assert.AreEqual("Nota (2).txt", FileNames.Free("Nota.txt", ["Nota.txt"]));
    }
}

[TestClass]
public class CommandStateTests
{
    readonly TempFolder temp = new();
    readonly List<Pane> panes = [];
    [TestCleanup] public void Clean() { panes.ForEach(p => p.Dispose()); temp.Dispose(); }

    async Task<Pane> Open(string folder)
    {
        var pane = new Pane(new NameSearch((_, _, _, _, _) => Task.FromResult<EverythingResult?>(new(1, [new(temp.File("trovato.txt", 1), "trovato.txt", false, 1, default, FileAttributes.Normal)]))), () => true);
        panes.Add(pane);
        await pane.OpenAsync(folder);
        return pane;
    }

    [TestMethod]
    public async Task ButtonsSayWhereThingsGo()
    {
        var file = temp.File(@"a\uno.txt", 2048);
        var (left, right) = (await Open(temp.Folder("a")), await Open(temp.Folder("Fatture")));
        var none = CommandState.For(left, right, otherIsRight: true);
        Assert.IsFalse(none.HasSelection);
        Assert.AreEqual("Copia a destra", none.CopyText);
        Assert.AreEqual(right.Folder, none.Destination);
        StringAssert.StartsWith(none.Hint, "Seleziona un file o una cartella");

        left.SelectedPaths = [file];
        var one = CommandState.For(left, right, true);
        Assert.IsTrue(one.HasSelection && one.CanRename);
        Assert.AreEqual("«uno.txt» (2 KB). «Copia a destra» ne mette una copia in «Fatture», «Sposta a destra» ce lo porta. Puoi anche trascinarlo.", one.Hint);
        Assert.AreEqual("Sposta a sinistra", CommandState.For(left, right, false).MoveText);
    }

    [TestMethod]
    public async Task WithoutAnotherUsableFolderTheUserChooses()
    {
        var file = temp.File(@"a\uno.txt");
        temp.File(@"a\due.txt");
        var (left, right) = (await Open(temp.Folder("a")), await Open(temp.Folder("a")));
        left.SelectedPaths = [.. left.Items.Select(e => e.Path)];
        void AssertAsks(Pane? other)
        {
            var state = CommandState.For(left, other, true);
            Assert.IsNull(state.Destination);
            Assert.AreEqual("Copia in…", state.CopyText);
            StringAssert.StartsWith(state.Hint, "2 elementi");
            Assert.IsFalse(state.CanRename);
        }
        AssertAsks(null);
        AssertAsks(right); // la stessa cartella
        await right.OpenAsync(temp.Folder("b"));
        await right.SearchAsync("x", true);
        AssertAsks(right); // mostra dei risultati: non è una cartella
    }

    [TestMethod]
    public async Task InResultsNothingNewCanBeCreated()
    {
        var pane = await Open(temp.Folder("a"));
        Assert.IsTrue(CommandState.For(pane, null, true).CanCreate);
        await pane.SearchAsync("x", true);
        var state = CommandState.For(pane, null, true);
        Assert.IsFalse(state.CanCreate);
        StringAssert.Contains(state.Hint, "Ctrl+Invio");
    }
}

[TestClass]
public class JobTextTests
{
    static JobLog Log(TempFolder temp, FileJob job, JobEnd end, params JobStep[] steps)
    {
        var log = JobLog.Create(temp.Path, job);
        foreach (var step in steps) log.Add(step);
        log.Finish(end);
        return log;
    }

    [TestMethod]
    public void OutcomesAreInPlainWords()
    {
        using var temp = new TempFolder();
        var ok = new JobEnd(false, null);
        JobStep S(string from, string? to) => new(from, to);
        string Text(FileJob job, JobEnd end, params JobStep[] steps) => Log(temp, job, end, steps).Describe();

        Assert.AreEqual("Copia di «a.txt» creata in «Fatture».", Text(new(JobKind.Copy, [], @"C:\Fatture"), ok, S(@"C:\a.txt", @"C:\Fatture\a.txt")));
        Assert.AreEqual("2 elementi copiati in «Fatture».", Text(new(JobKind.Copy, [], @"C:\Fatture"), ok, S(@"C:\a", @"C:\Fatture\a"), S(@"C:\b", @"C:\Fatture\b")));
        Assert.AreEqual("«a.txt» ora è in «Fatture».", Text(new(JobKind.Move, [], @"C:\Fatture"), ok, S(@"C:\a.txt", @"C:\Fatture\a.txt")));
        Assert.AreEqual("2 elementi ora sono in «Fatture».", Text(new(JobKind.Move, [], @"C:\Fatture"), ok, S(@"C:\a", @"C:\Fatture\a"), S(@"C:\b", @"C:\Fatture\b")));
        Assert.AreEqual("«a.txt» ora si chiama «b.txt».", Text(new(JobKind.Rename, []), ok, S(@"C:\a.txt", @"C:\b.txt")));
        Assert.AreEqual("Cartella «Nuova» creata.", Text(new(JobKind.NewFolder, [], @"C:\"), ok, S(@"C:\Nuova", @"C:\Nuova")));
        Assert.AreEqual("File «Nota.txt» creato.", Text(new(JobKind.NewFile, [], @"C:\"), ok, S(@"C:\Nota.txt", @"C:\Nota.txt")));
        Assert.AreEqual("«a.txt» è nel cestino.", Text(new(JobKind.Recycle, []), ok, S(@"C:\a.txt", @"C:\$R.txt")));
        Assert.AreEqual("2 elementi sono nel cestino.", Text(new(JobKind.Recycle, []), ok, S(@"C:\a", @"C:\$R1"), S(@"C:\b", @"C:\$R2")));
        Assert.AreEqual("«a.txt» eliminato. Lo trovi nel cestino di OneDrive sul web.", Text(new(JobKind.Recycle, [], PermanentOk: true), ok, S(@"C:\a.txt", null)));
        Assert.AreEqual("«a.txt» eliminato per sempre.", Text(new(JobKind.Delete, []), ok, S(@"C:\a.txt", null)));
        Assert.AreEqual("Annullato: tutto è tornato com'era.", Text(new(JobKind.Undo, []), ok, S(@"C:\a", @"C:\b")));
        Assert.AreEqual("Niente da fare: gli elementi sono già lì.", Text(new(JobKind.Move, [@"C:\a"], @"C:\"), ok));
    }

    [TestMethod]
    public void FailuresSayWhatWasDoneAnyway()
    {
        using var temp = new TempFolder();
        Assert.AreEqual("Non fatto. Un file è in uso.", Log(temp, new(JobKind.Move, [], @"C:\F"), new(true, "Un file è in uso.")).Describe());
        Assert.AreEqual("«a» ora è in «F». Attenzione: Un file è in uso.",
            Log(temp, new(JobKind.Move, [], @"C:\F"), new(true, "Un file è in uso."), new(@"C:\a", @"C:\F\a"), new(@"C:\b", null, Error: "Un file è in uso.")).Describe());
        Assert.AreEqual("Operazione interrotta.", Log(temp, new(JobKind.Copy, [], @"C:\F"), new(true, null)).Describe());
    }
}

[TestClass]
public class OnlineOnlyTests
{
    [TestMethod]
    public void CountsFilesEverywhereInsideACloudFolder()
    {
        using var temp = new TempFolder();
        void Online(string relative, int size) => File.SetAttributes(temp.File(relative, size), FileAttributes.Offline);
        Online(@"cloud\a.bin", 10);
        Online(@"cloud\sub\sub\b.bin", 20);
        temp.File(@"cloud\sub\qui.bin", 40);
        Online(@"fuori\c.bin", 80); // attributo uguale, ma non è in una cartella cloud
        string[] roots = [Path.Combine(temp.Path, "Cloud")];
        string At(string r) => Path.Combine(temp.Path, r);

        Assert.AreEqual(new OnlineOnly(1, 10, 1), OnlineOnly.Count([At(@"cloud\a.bin")], roots, default));
        Assert.AreEqual(new OnlineOnly(1, 20, 2), OnlineOnly.Count([At(@"cloud\sub")], roots, default));
        Assert.AreEqual(new OnlineOnly(2, 30, 3), OnlineOnly.Count([temp.Path], roots, default)); // una cartella che contiene quella cloud
        Assert.AreEqual(new OnlineOnly(0, 0, 1), OnlineOnly.Count([At("fuori"), At(@"cloud\sub\qui.bin"), At("manca")], roots, default));
    }
}

[TestClass]
public class PaneAfterJobTests
{
    readonly TempFolder temp = new();
    Pane pane = null!;
    [TestCleanup] public void Clean() { pane.Dispose(); temp.Dispose(); }

    JobLog Log(JobKind kind, params (string, string?)[] steps)
    {
        var log = JobLog.Create(temp.Folder("registri"), new(kind, []));
        foreach (var (from, to) in steps) log.Add(new(from, to));
        return log;
    }

    [TestMethod]
    public async Task NewItemsAreSelectedInTheirFolder()
    {
        temp.File(@"a\uno.txt");
        pane = new Pane(new NameSearch((_, _, _, _, _) => Task.FromResult<EverythingResult?>(null)), () => true);
        await pane.OpenAsync(temp.Folder("a"));
        string[] created = [temp.File(@"a\due.txt"), temp.File(@"a\tre.txt")];
        await pane.ShowOutcomeAsync(Log(JobKind.Copy, [.. created.Select(c => ("x", (string?)c))]));
        Assert.HasCount(3, pane.Items);
        CollectionAssert.AreEquivalent(created, pane.SelectedPaths.ToArray());
        Assert.IsFalse(pane.CanGoBack);
    }

    [TestMethod]
    public async Task TheUsersNewSelectionIsKept()
    {
        var mine = temp.File(@"a\uno.txt");
        pane = new Pane(new NameSearch((_, _, _, _, _) => Task.FromResult<EverythingResult?>(null)), () => true);
        await pane.OpenAsync(temp.Folder("a"));
        var atStart = pane.SelectedPaths;
        pane.SelectedPaths = [mine]; // mentre la copia è in corso
        await pane.ShowOutcomeAsync(Log(JobKind.Copy, ("x", temp.File(@"a\due.txt"))), atStart);
        Assert.HasCount(2, pane.Items);
        CollectionAssert.AreEqual(new[] { mine }, pane.SelectedPaths.ToArray());
        // Ciò che era selezionato prima ed è sparito, per esempio rinominandolo, non conta come una scelta.
        File.Delete(mine);
        await pane.RefreshAsync();
        await pane.ShowOutcomeAsync(Log(JobKind.Rename, (mine, temp.File(@"a\tre.txt"))), [mine]);
        CollectionAssert.AreEqual(new[] { Path.Combine(temp.Path, @"a\tre.txt") }, pane.SelectedPaths.ToArray());
    }

    [TestMethod]
    public async Task TheNextOneDoesNotReplaceTheUsersNewSelection()
    {
        string[] files = [temp.File(@"a\uno.txt"), temp.File(@"a\due.txt"), temp.File(@"a\tre.txt")];
        pane = new Pane(new NameSearch((_, _, _, _, _) => Task.FromResult<EverythingResult?>(null)), () => true);
        await pane.OpenAsync(temp.Folder("a"));
        pane.SelectedPaths = [files[1]];
        var next = pane.After([files[1]]);
        Assert.AreEqual(files[2], next, "in ordine di nome: due, tre, uno");
        pane.SelectedPaths = [files[0]]; // mentre l'operazione è in corso
        File.Delete(files[1]);
        await pane.ShowOutcomeAsync(Log(JobKind.Recycle, (files[1], null)), [files[1]], next);
        CollectionAssert.AreEqual(new[] { files[0] }, pane.SelectedPaths.ToArray());
    }

    /// <summary>Un clic arrivato mentre la cartella si rilegge vale più del file successivo: il prossimo Canc toccherebbe un altro file.</summary>
    [TestMethod]
    public async Task ASelectionMadeWhileReadingAgainStays()
    {
        string[] files = [temp.File(@"a\due.txt"), temp.File(@"a\tre.txt"), temp.File(@"a\uno.txt")];
        var gate = Task.CompletedTask;
        pane = new Pane(new NameSearch((_, _, _, _, _) => Task.FromResult<EverythingResult?>(null)), () => true,
            async (path, hidden, ct) => { await gate; return await FolderReader.ReadAsync(path, hidden, ct); });
        await pane.OpenAsync(temp.Folder("a"));
        pane.SelectedPaths = [files[0]];
        File.Delete(files[0]);
        var open = new TaskCompletionSource();
        gate = open.Task;
        var shown = pane.ShowOutcomeAsync(Log(JobKind.Recycle, (files[0], null)), [files[0]], files[1]);
        pane.SelectedPaths = [files[2]];
        open.SetResult();
        await shown;
        CollectionAssert.AreEqual(new[] { files[2] }, pane.SelectedPaths.ToArray());
    }

    [TestMethod]
    public async Task ManyFilesDoNotFreezeTheWindow()
    {
        var files = Enumerable.Range(0, 10_000).Select(i => $@"{temp.Path}\{i}.txt").ToArray();
        pane = new Pane(new NameSearch((_, _, _, _, _) => Task.FromResult<EverythingResult?>(null)), () => true);
        await pane.OpenAsync(temp.Path);
        var log = JobLog.Create(temp.Folder("registri"), new(JobKind.Recycle, files));
        foreach (var file in files) log.Add(new(file, null));
        var watch = System.Diagnostics.Stopwatch.StartNew();
        await pane.ShowOutcomeAsync(log, [], temp.File("resta.txt"));
        Assert.IsLessThan(1000, watch.ElapsedMilliseconds);
    }

    [TestMethod]
    public async Task ResultsFollowTheFilesWithoutSearchingAgain()
    {
        string[] files = [temp.File(@"r\resta.txt", 1), temp.File(@"r\sposta.txt", 2), temp.File(@"r\via.txt", 3), temp.File(@"r\cart\dentro.txt", 4)];
        var searches = 0;
        pane = new Pane(new NameSearch((_, _, _, _, _) => { searches++; return Task.FromResult<EverythingResult?>(new(4, [.. files.Select(f => FolderReader.FromPath(f)!)])); }), () => true);
        await pane.OpenAsync(temp.Path);
        await pane.SearchAsync("x", true);
        File.Move(files[1], temp.Folder("r") + @"\Spostato.txt");
        File.Delete(files[2]);
        Directory.Move(Path.GetDirectoryName(files[3])!, Path.Combine(temp.Path, "altrove"));
        await pane.ShowOutcomeAsync(Log(JobKind.Move, (files[1], Path.Combine(temp.Path, @"r\Spostato.txt")), (files[2], null), (Path.GetDirectoryName(files[3])!, Path.Combine(temp.Path, "altrove"))));

        CollectionAssert.AreEquivalent(new[] { "resta.txt", "Spostato.txt", "dentro.txt" }, pane.Items.Select(e => e.Name).ToArray());
        Assert.IsTrue(pane.Items.All(e => File.Exists(e.Path)));
        Assert.AreEqual(3, pane.Total);
        Assert.AreEqual(1, searches);
        Assert.IsTrue(pane.IsSearching);
    }

    [TestMethod]
    public async Task AnOpenFolderCanBeRenamedAndIsFollowed()
    {
        temp.File(@"t\cart\sub\uno.txt");
        pane = new Pane(new NameSearch((_, _, _, _, _) => Task.FromResult<EverythingResult?>(null)), () => true);
        await pane.OpenAsync(Path.Combine(temp.Path, @"t\cart\sub"));
        await Task.Delay(300); // l'osservatore è partito
        var (from, to) = (Path.Combine(temp.Path, @"t\cart"), Path.Combine(temp.Path, @"t\nuovo"));
        pane.Release([from]);
        Directory.Move(from, to);
        await pane.ShowOutcomeAsync(Log(JobKind.Rename, (from, to)));
        Assert.AreEqual(Path.Combine(to, "sub"), pane.Folder);
        Assert.IsNull(pane.Notice);
        await Task.Delay(300);
        temp.File(@"t\nuovo\sub\due.txt");
        for (var i = 0; i < 100 && pane.Items.Count < 2; i++) await Task.Delay(50);
        Assert.HasCount(2, pane.Items, "l'osservatore deve ripartire");
    }
}

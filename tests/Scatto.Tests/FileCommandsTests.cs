using Scatto.Core;

namespace Scatto.Tests;

/// <summary>I comandi completi: domande finte, operazioni vere nel processo separato.</summary>
[TestClass, DoNotParallelize]
public class FileCommandsTests : OperationsTestBase
{
    readonly List<string> asked = [];
    readonly List<string> said = [];
    readonly List<Pane> panes = [];
    string? name = "";
    bool yes = true;
    string[] roots = [];
    JobRunner runner = null!;
    FileCommands commands = null!;

    [TestInitialize]
    public void Start()
    {
        runner = new(Logs, Path.Combine(AppContext.BaseDirectory, "FindAndFile.exe"));
        commands = new(runner, new((title, proposal, check) => { asked.Add($"{title}: {proposal}"); Assert.IsTrue(name is null || check(name).Error is null); return name; },
            (title, text, button) => { asked.Add($"{title} {text} [{button}]"); return yes; },
            (title, _) => { asked.Add(title); return null; }), () => panes, _ => roots);
        commands.Said += (text, _) => said.Add(text);
        panes.Clear();
    }

    [TestCleanup] public void Stop() { panes.ForEach(p => p.Dispose()); }

    async Task<Pane> Open(string path)
    {
        var pane = new Pane(new NameSearch((_, _, _, _, _) => Task.FromResult<EverythingResult?>(null)), () => true);
        await pane.OpenAsync(path);
        panes.Add(pane);
        return pane;
    }

    [TestMethod]
    public async Task CreateRenameMoveAndUndoEverything()
    {
        var (left, right) = (await Open(temp.Folder(@"t\a")), await Open(temp.Folder(@"t\b")));
        name = " Progetto è ";
        await commands.NewFolderAsync(left.Folder);
        CollectionAssert.AreEqual(new[] { At(@"t\a\Progetto è") }, left.SelectedPaths.ToArray());
        name = "nota.txt";
        await commands.NewFileAsync(left.Folder);
        name = "appunti.txt";
        await commands.RenameAsync(At(@"t\a\nota.txt"));
        await right.OpenAsync(At(@"t\a\Progetto è")); // aperta di là: non deve impedire lo spostamento
        await Task.Delay(300);
        await commands.TransferAsync(JobKind.Move, [At(@"t\a\Progetto è"), At(@"t\a\appunti.txt")], At(@"t\b"));

        Assert.AreEqual(@"a\ b\ b\Progetto è\ b\appunti.txt=", Tree("t"));
        Assert.AreEqual(At(@"t\b\Progetto è"), right.Folder);
        Assert.IsEmpty(left.Items);
        CollectionAssert.AreEqual(new[] { "Nuova cartella: Nuova cartella", "Nuovo file di testo: Nuovo documento.txt", "Rinomina il file: nota.txt" }, asked);
        StringAssert.StartsWith(said[^1], "2 elementi ora sono in «b».");

        for (var i = 0; i < 4; i++) await commands.UndoAsync();
        Assert.AreEqual(@"a\ b\", Tree("t"));
        await commands.UndoAsync();
        Assert.AreEqual("Non c'è nulla da annullare.", said[^1]);
        DeleteMine();
    }

    /// <summary>Toglie dal cestino ciò che gli annullamenti di questo test vi hanno messo.</summary>
    void DeleteMine() => DeleteFromBin([.. Directory.GetFiles(Logs).Select(f => JobLog.Load(f)!).SelectMany(l => l.Done).Select(s => s.Result).OfType<string>().Where(r => InBin(r) && (File.Exists(r) || Directory.Exists(r)))]);

    /// <summary>Per smistare tanti file uno dopo l'altro.</summary>
    [TestMethod]
    [DataRow("b", "c")]
    [DataRow("d", "c")]
    [DataRow("a b", "c")]
    [DataRow("a d", "c")]
    [DataRow("a b c d", "")]
    public async Task AfterMovingTheNextOneIsSelected(string moved, string next)
    {
        foreach (var file in "abcd") temp.File($@"t\{file}");
        var left = await Open(At("t"));
        string[] sources = [.. moved.Split(' ').Select(n => At($@"t\{n}"))];
        left.SelectedPaths = sources;
        await commands.TransferAsync(JobKind.Move, sources, temp.Folder("altrove"));

        Assert.AreEqual(next, string.Join(' ', left.SelectedPaths.Select(p => Path.GetFileName(p))));
    }

    [TestMethod]
    public async Task AmongResultsTooTheNextOneIsSelected()
    {
        string[] files = [temp.File(@"t\a"), temp.File(@"t\b")];
        var pane = new Pane(new NameSearch((_, _, _, _, _) => Task.FromResult<EverythingResult?>(new(2, [.. files.Select(f => FolderReader.FromPath(f)!)]))), () => true);
        panes.Add(pane);
        await pane.OpenAsync(At("t"));
        await pane.SearchAsync("x", true);
        pane.SelectedPaths = [files[0]];
        await commands.TransferAsync(JobKind.Move, [files[0]], temp.Folder("altrove"));

        CollectionAssert.AreEqual(new[] { files[1] }, pane.SelectedPaths.ToArray());
    }

    /// <summary>Un file trascinato da fuori, o copiato, non deve cambiare ciò che l'utente ha selezionato.</summary>
    [TestMethod]
    public async Task OtherFilesDoNotMoveTheSelection()
    {
        foreach (var file in "abc") temp.File($@"t\{file}");
        var left = await Open(At("t"));
        await commands.TransferAsync(JobKind.Move, [At(@"t\a")], temp.Folder("altrove"));
        Assert.IsEmpty(left.SelectedPaths);
        left.SelectedPaths = [At(@"t\b")];
        await commands.TransferAsync(JobKind.Copy, [At(@"t\b")], temp.Folder("altrove"));
        CollectionAssert.AreEqual(new[] { At(@"t\b") }, left.SelectedPaths.ToArray());
    }

    [TestMethod]
    public async Task GivingUpChangesNothing()
    {
        var file = temp.Text(@"t\uno.txt", "1");
        name = null;
        await commands.NewFolderAsync(At("t"));
        await commands.RenameAsync(file);
        await commands.TransferAsync(JobKind.Copy, [file], null);
        name = "uno.txt";
        await commands.RenameAsync(file);
        Assert.IsEmpty(said);
        Assert.AreEqual("uno.txt=1", Tree("t"));
        Assert.AreEqual("Scegli dove copiare", asked[2]);
    }

    [TestMethod]
    public async Task RecyclingAsksNothingAndCanBeUndone()
    {
        var file = temp.Text(@"t\uno.txt", "1");
        var pane = await Open(At("t"));
        await commands.RecycleAsync([file]);
        Assert.IsEmpty(asked);
        Assert.IsEmpty(pane.Items);
        StringAssert.StartsWith(said[^1], "«uno.txt» è nel cestino.");
        await commands.UndoAsync();
        Assert.HasCount(1, pane.Items);
        Assert.AreEqual("uno.txt=1", Tree("t"));
    }

    [TestMethod]
    [DataRow(false), DataRow(true)]
    public async Task WithoutABinTheUserDecides(bool delete)
    {
        var deep = Path.Combine([temp.Path, .. Enumerable.Repeat(new string('s', 20), 25)]);
        var file = temp.Text(Path.GetRelativePath(temp.Path, Path.Combine(deep, "uno.txt")), "1");
        yes = delete;
        await commands.RecycleAsync([file]);
        StringAssert.StartsWith(asked.Single(), "Non può andare nel cestino Il cestino non accetta «uno.txt»");
        Assert.AreEqual(!delete, File.Exists(file));
        if (delete) Assert.AreEqual("«uno.txt» eliminato per sempre.", said[^1]);
    }

    /// <summary>Tipico dei risultati di una ricerca: "Fatture" e "Fatture\fattura.txt".</summary>
    [TestMethod]
    public async Task AFileInsideASelectedFolderGoesWithIt()
    {
        var file = temp.Text(@"t\da\fatture\uno.txt", "1");
        temp.Folder(@"t\a");
        var before = Tree("t");
        await commands.TransferAsync(JobKind.Move, [file, At(@"t\da\fatture")], At(@"t\a"));
        Assert.AreEqual(@"a\ a\fatture\ a\fatture\uno.txt=1 da\", Tree("t"));
        await commands.UndoAsync();
        Assert.AreEqual(before, Tree("t"));
        await commands.RecycleAsync([At(@"t\da\fatture"), file]);
        await commands.UndoAsync();
        Assert.AreEqual(before, Tree("t"));
    }

    [TestMethod]
    public async Task TheCloudQuestionTellsEverythingThatWouldGo()
    {
        for (var i = 0; i < 4; i++) temp.Text($@"cloud\sub\{i}.txt", "1");
        File.SetAttributes(At(@"cloud\sub\0.txt"), FileAttributes.Offline);
        var rootReads = 0;
        commands = new(runner, new((_, _, _) => null, (title, text, _) => { asked.Add($"{title} {text}"); return false; }, (_, _) => null), () => panes, _ => { rootReads++; return [At("cloud")]; });
        commands.Said += (text, _) => said.Add(text);
        await commands.RecycleAsync([At(@"cloud\sub"), .. Enumerable.Range(0, 50).Select(i => temp.Text($@"cloud\altri\{i}.txt", "1"))]);
        StringAssert.Contains(asked.Single(), "4 file in tutto");
        Assert.AreEqual(1, rootReads, "costa decine di millisecondi: con centinaia di file sembrerebbe bloccato");

        await commands.RecycleAsync([temp.Path]);
        Assert.HasCount(1, asked);
        StringAssert.Contains(said.Single(), "contiene una cartella sincronizzata");
        Assert.IsTrue(Directory.Exists(At("cloud")));
    }

    [TestMethod]
    public async Task OnlineOnlyFilesAreNeverTouchedWithoutAsking()
    {
        var online = temp.Text(@"cloud\sub\via.txt", "12345");
        File.SetAttributes(online, FileAttributes.Offline);
        var here = temp.Text(@"cloud\qui.txt", "1");
        temp.Folder("fuori");
        temp.Folder(@"cloud\altra");
        roots = [At("cloud")];
        yes = false;

        await commands.RecycleAsync([At(@"cloud\sub"), here]);
        StringAssert.StartsWith(asked[^1], "Eliminare da tutti i dispositivi? Un file è solo su OneDrive");
        await commands.TransferAsync(JobKind.Copy, [At("cloud")], At("fuori"));
        StringAssert.Contains(asked[^1], "(5 byte)");
        await commands.TransferAsync(JobKind.Move, [online], At("fuori"));
        Assert.HasCount(3, asked);
        Assert.IsEmpty(said);
        Assert.IsTrue(File.Exists(online) && File.Exists(here));

        await commands.TransferAsync(JobKind.Move, [online], At(@"cloud\altra")); // resta su OneDrive: niente da scaricare, niente da chiedere
        Assert.HasCount(3, asked);
        Assert.IsTrue(File.Exists(At(@"cloud\altra\via.txt")));
    }
}

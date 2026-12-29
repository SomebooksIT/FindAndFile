using Scatto.Core;

namespace Scatto.Tests;

/// <summary>Quali file finiscono in ogni gruppo, e quali copie si possono buttare.</summary>
[TestClass]
public class CleanupTests
{
    readonly TempFolder temp = new();
    readonly CopyFinder finder = new();
    [TestCleanup] public void Cleanup() => temp.Dispose();

    async Task<string> CopiesAsync()
    {
        var items = await FolderReader.ReadAsync(temp.Path, true, default);
        await finder.ReadAsync(items, default);
        return Names(finder.Known(items));
    }

    static string Names(IReadOnlyDictionary<string, string> copies) =>
        string.Join(", ", copies.Select(c => $"{Path.GetFileName(c.Key)} = {Path.GetFileName(c.Value)}").Order(StringComparer.Ordinal));

    string Dated(string name, string content, int year)
    {
        var path = temp.Text(name, content);
        File.SetLastWriteTime(path, new(year, 1, 1));
        return path;
    }

    [TestMethod]
    [DataRow("Setup.EXE", CleanupGroup.Programs)]
    [DataRow("a.msi", CleanupGroup.Programs)]
    [DataRow("a.zip", CleanupGroup.Archives)]
    [DataRow("a.docx", CleanupGroup.Documents)]
    [DataRow("a.pdf", CleanupGroup.Documents)]
    [DataRow("a.jpeg", CleanupGroup.Pictures)]
    [DataRow("a.mp4", CleanupGroup.Media)]
    [DataRow("a.xyz", CleanupGroup.Other)]
    [DataRow("senza", CleanupGroup.Other)]
    public void EveryFileHasAGroup(string name, CleanupGroup group) =>
        Assert.AreEqual(group, Core.Cleanup.GroupOf(new(name, name, false, 1, default, FileAttributes.Normal)));

    [TestMethod]
    public async Task CopiesHaveTheSameContentWhateverTheirName()
    {
        Dated("foto.jpg", "uno", 2020);
        Dated("altro nome.txt", "uno", 2021);
        Dated("diverso.jpg", "due", 2020); // stessa dimensione
        temp.File("vuoto.txt");
        temp.File("vuoto2.txt");
        Assert.AreEqual("altro nome.txt = foto.jpg", await CopiesAsync());
    }

    /// <summary>Resta il nome pulito; a parità il più vecchio, poi il più corto.</summary>
    [TestMethod]
    [DataRow("a (1).txt", 2020, "a.txt", 2024, "a (1).txt = a.txt")]
    [DataRow("a - Copia.txt", 2020, "a.txt", 2024, "a - Copia.txt = a.txt")]
    [DataRow("a - Copia (2).txt", 2020, "a.txt", 2024, "a - Copia (2).txt = a.txt")]
    [DataRow("a - Copy.txt", 2020, "b.txt", 2024, "a - Copy.txt = b.txt")]
    [DataRow("a(1).txt", 2020, "a(2).txt", 2024, "a(2).txt = a(1).txt")]
    [DataRow("nuovo.txt", 2024, "vecchissimo.txt", 2020, "nuovo.txt = vecchissimo.txt")]
    [DataRow("lungo.txt", 2020, "x.txt", 2020, "lungo.txt = x.txt")]
    public async Task TheOriginalIsKept(string first, int firstYear, string second, int secondYear, string expected)
    {
        Dated(first, "uno", firstYear);
        Dated(second, "uno", secondYear);
        Assert.AreEqual(expected, await CopiesAsync());
    }

    /// <summary>Se provasse ad aprire quello online, il blocco qui sotto non cambierebbe nulla: lo esclude prima.</summary>
    [TestMethod]
    public async Task OnlineAndBusyFilesAreLeftOut()
    {
        temp.Text("a.txt", "uno");
        File.SetAttributes(temp.Text("online.txt", "uno"), FileAttributes.Offline);
        using var busy = new FileStream(temp.Text("occupato.txt", "uno"), FileMode.Open, FileAccess.Read, FileShare.None);
        Assert.AreEqual("", await CopiesAsync());
    }

    /// <summary>Senza l'originale, una delle copie prende il suo posto: non possono mai essere tutte da buttare.</summary>
    [TestMethod]
    public async Task WhenTheOriginalGoesACopyTakesItsPlace()
    {
        var original = Dated("a.txt", "uno", 2020);
        Dated("a (1).txt", "uno", 2021);
        Dated("a (2).txt", "uno", 2022);
        Assert.AreEqual("a (1).txt = a.txt, a (2).txt = a.txt", await CopiesAsync());
        File.Delete(original);
        Assert.AreEqual("a (2).txt = a (1).txt", Names(finder.Known(await FolderReader.ReadAsync(temp.Path, true, default))), "senza rileggere nulla");
    }

    [TestMethod]
    public async Task AFileChangedMeanwhileIsReadAgain()
    {
        Dated("a.txt", "uno", 2020);
        var copy = Dated("b.txt", "due", 2021);
        var before = await FolderReader.ReadAsync(temp.Path, true, default);
        File.WriteAllText(copy, "uno");
        await finder.ReadAsync(before, default);
        Assert.AreEqual("", Names(finder.Known(before)), "l'elenco è di prima della modifica: non vale");
        Assert.AreEqual("b.txt = a.txt", await CopiesAsync());
        File.WriteAllText(copy, "tre");
        Assert.AreEqual("", await CopiesAsync());
    }

    /// <summary>"Libera spazio" di OneDrive può passare dopo la lettura dell'elenco: aprirlo lo riscaricherebbe.</summary>
    [TestMethod]
    public async Task AFileGoneOnlineMeanwhileIsNotOpened()
    {
        temp.Text("a.txt", "uno");
        var online = temp.Text("b.txt", "uno");
        var before = await FolderReader.ReadAsync(temp.Path, true, default);
        File.SetAttributes(online, FileAttributes.Offline);
        await finder.ReadAsync(before, default);
        Assert.AreEqual("", Names(finder.Known(before)));
    }

    [TestMethod]
    public async Task ReadingTwiceReadsNothingNew()
    {
        temp.Text("a.txt", "uno");
        temp.Text("b.txt", "uno");
        var items = await FolderReader.ReadAsync(temp.Path, true, default);
        Assert.IsTrue(await finder.ReadAsync(items, default));
        Assert.IsFalse(await finder.ReadAsync(items, default));
    }
}

/// <summary>L'elenco di una cartella ristretto a un gruppo.</summary>
[TestClass]
public class PaneCleanupTests
{
    readonly TempFolder temp = new();
    Pane pane = null!;
    [TestInitialize]
    public async Task Open()
    {
        temp.File(@"f\setup.exe", 100);
        temp.File(@"f\nota.pdf", 30);
        File.SetLastWriteTime(temp.File(@"f\vecchio.exe", 200), DateTime.Now.AddYears(-2));
        temp.Text(@"f\foto.jpg", "uguale");
        File.SetLastWriteTime(temp.Path + @"\f\foto.jpg", DateTime.Now.AddDays(-2));
        temp.Text(@"f\foto (1).jpg", "uguale");
        temp.Folder(@"f\cartella");
        pane = new Pane(new NameSearch((_, _, _, _, _) => Task.FromResult<EverythingResult?>(null)), () => true);
        await pane.OpenAsync(temp.Folder("f"));
    }
    [TestCleanup] public void Cleanup() { pane.Dispose(); temp.Dispose(); }

    string At(string name) => Path.Combine(temp.Path, "f", name);
    string Shown => string.Join(", ", pane.Items.Select(e => e.Name));
    string Groups => string.Join(", ", pane.Groups.Select(g => $"{g.Group} {g.Count} {g.Size}"));
    static async Task Until(Func<bool> condition) { for (var i = 0; i < 500 && !condition(); i++) await Task.Delay(10); Assert.IsTrue(condition()); }
    async Task CleanAsync() { pane.ToggleCleanup(); await Until(() => !pane.IsComparing); }

    [TestMethod]
    public async Task GroupsHaveNumbersAndWeights()
    {
        Assert.IsFalse(pane.IsCleaning);
        await CleanAsync();
        Assert.HasCount(6, pane.Items, "«Tutti» è l'elenco di sempre");
        Assert.AreEqual("Programs 2 300, Copies 1 6, Documents 1 30, Pictures 2 12", Groups);

        pane.ShowGroup(CleanupGroup.Programs, onlyOld: false);
        Assert.AreEqual("setup.exe, vecchio.exe", Shown);
        Assert.AreEqual(2, pane.Total);
        pane.ShowGroup(CleanupGroup.Copies, onlyOld: false);
        Assert.AreEqual("foto (1).jpg", Shown);
        Assert.AreEqual(At("foto.jpg"), pane.OriginalOf(At("foto (1).jpg")));

        pane.ToggleCleanup();
        Assert.HasCount(6, pane.Items);
        Assert.AreEqual(CleanupGroup.All, pane.Group);
    }

    [TestMethod]
    public async Task OnlyOldNarrowsEveryGroup()
    {
        await CleanAsync();
        pane.ShowGroup(CleanupGroup.Programs, onlyOld: true);
        Assert.AreEqual("vecchio.exe", Shown);
        Assert.AreEqual("Programs 1 200", Groups);
        pane.ShowGroup(CleanupGroup.All, onlyOld: true);
        Assert.AreEqual("vecchio.exe", Shown);
        pane.ShowGroup(CleanupGroup.Pictures, onlyOld: true);
        Assert.AreEqual("Programs 1 200, Pictures 0 0", Groups, "il gruppo scelto resta anche vuoto");
    }

    /// <summary>I file nascosti dal gruppo devono sopravvivere a tutto ciò che riordina o sostituisce l'elenco.</summary>
    [TestMethod]
    public async Task HiddenFilesComeBack()
    {
        await CleanAsync();
        pane.ShowGroup(CleanupGroup.Programs, onlyOld: false);
        await pane.SortByAsync(SortColumn.Size);
        await pane.SortByAsync(SortColumn.Size);
        Assert.AreEqual("vecchio.exe, setup.exe", Shown);
        pane.ShowGroup(CleanupGroup.All, onlyOld: false);
        Assert.HasCount(6, pane.Items);
        pane.ShowGroup(CleanupGroup.Programs, onlyOld: false);
        await pane.RefreshAsync();
        Assert.AreEqual("vecchio.exe, setup.exe", Shown);
        await pane.SearchAsync("nota", false);
        Assert.AreEqual("nota.pdf", Shown);
        await pane.EndSearchAsync();
        Assert.AreEqual("vecchio.exe, setup.exe", Shown);
        pane.ShowGroup(CleanupGroup.All, onlyOld: false);
        Assert.HasCount(6, pane.Items);
    }

    [TestMethod]
    public async Task AnotherFolderStartsFromAll()
    {
        await CleanAsync();
        pane.ShowGroup(CleanupGroup.Programs, onlyOld: true);
        await pane.OpenAsync(temp.Path);
        Assert.IsTrue(pane.IsCleaning);
        Assert.AreEqual((CleanupGroup.All, false, "f"), (pane.Group, pane.OnlyOld, Shown));
    }

    [TestMethod]
    public async Task ASelectionOutOfSightIsDropped()
    {
        await CleanAsync();
        pane.SelectedPaths = [At("nota.pdf"), At("setup.exe")];
        pane.ShowGroup(CleanupGroup.Programs, onlyOld: false);
        CollectionAssert.AreEqual(new[] { At("setup.exe") }, pane.SelectedPaths.ToArray(), "un comando non deve toccare file che non si vedono");
    }

    /// <summary>Una cartella appena creata, o un file appena arrivato, non devono sembrare spariti.</summary>
    [TestMethod]
    public async Task WhatJustArrivedIsShown()
    {
        await CleanAsync();
        pane.ShowGroup(CleanupGroup.Programs, onlyOld: false);
        var log = JobLog.Create(temp.Folder("registri"), new(JobKind.NewFolder, [], temp.Path + @"\f", "Nuova"));
        log.Add(new("", temp.Folder(@"f\Nuova")));
        await pane.ShowOutcomeAsync(log);
        Assert.AreEqual(CleanupGroup.All, pane.Group);
        CollectionAssert.AreEqual(new[] { At("Nuova") }, pane.SelectedPaths.ToArray());
    }

    [TestMethod]
    public async Task WithoutTheOriginalTheLastCopyIsSafe()
    {
        await CleanAsync();
        pane.ShowGroup(CleanupGroup.Copies, onlyOld: false);
        pane.SelectedPaths = [At("foto (1).jpg")];
        File.Delete(At("foto.jpg"));
        await pane.RefreshAsync();
        Assert.AreEqual("", Shown);
        Assert.IsEmpty(pane.SelectedPaths);
    }

    /// <summary>Un file aperto dal confronto impedirebbe di rinominare o spostare la cartella.</summary>
    [TestMethod]
    [DataRow(true)]
    [DataRow(false)]
    public async Task ComparingNeverHoldsTheFolder(bool release)
    {
        Big("grande1.bin"); Big("grande2.bin");
        await pane.RefreshAsync();
        pane.ToggleCleanup();
        await Task.Delay(100);
        Assert.IsTrue(pane.IsComparing);
        if (release) pane.Release([temp.Path + @"\f"]);
        else pane.IsShown = false;
        Assert.IsFalse(pane.IsComparing);
        await Task.Delay(300);
        Directory.Move(temp.Path + @"\f", temp.Path + @"\g");
        Directory.Move(temp.Path + @"\g", temp.Path + @"\f");
        pane.IsShown = true;
        await pane.RefreshAsync();
        Assert.IsTrue(pane.IsComparing, "poi riprende da solo");
    }

    /// <summary>Finché arrivano altri file, un confronto lungo deve comunque arrivare in fondo.</summary>
    [TestMethod]
    public async Task ChangesDoNotRestartTheComparison()
    {
        Big("grande1.bin", 300); Big("grande2.bin", 300);
        await pane.RefreshAsync();
        pane.ToggleCleanup();
        for (var i = 0; i < 100 && !pane.Groups.Any(g => g is { Group: CleanupGroup.Copies, Size: > 1000 }); i++)
        {
            temp.File($@"f\arrivo{i}.txt", 1000 + i);
            await pane.RefreshAsync();
            await Task.Delay(50);
        }
        Assert.IsTrue(pane.Groups.Any(g => g is { Group: CleanupGroup.Copies, Size: > 1000 }));
    }

    void Big(string name, int megabytes = 2000)
    {
        using var file = File.Create(At(name));
        file.SetLength((long)megabytes << 20);
    }

    /// <summary>Chi ha tenuto la data vecchia cambiando il contenuto si scopre almeno riaprendo la pulizia.</summary>
    [TestMethod]
    public async Task OpeningAgainReadsAgain()
    {
        await CleanAsync();
        var date = File.GetLastWriteTime(At("foto (1).jpg"));
        File.WriteAllText(At("foto (1).jpg"), "divers");
        File.SetLastWriteTime(At("foto (1).jpg"), date);
        pane.ToggleCleanup();
        await CleanAsync();
        Assert.IsFalse(pane.Groups.Any(g => g.Group == CleanupGroup.Copies));
    }

    [TestMethod]
    public async Task ANewCopyIsFoundByItself()
    {
        await CleanAsync();
        pane.ShowGroup(CleanupGroup.Copies, onlyOld: false);
        temp.File(@"f\setup2.exe", 100);
        await pane.RefreshAsync();
        await Until(() => Shown == "foto (1).jpg, setup2.exe");
    }
}

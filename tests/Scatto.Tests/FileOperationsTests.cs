using System.Security.AccessControl;
using System.Security.Principal;
using Scatto.Core;

namespace Scatto.Tests;

/// <summary>Le operazioni vere di Windows, senza finestre, solo su cartelle temporanee. Ciò che finisce nel cestino viene sempre ripreso.</summary>
public abstract class OperationsTestBase
{
    private protected readonly TempFolder temp = new();
    protected string Logs => Path.Combine(temp.Path, "registri");

    [TestCleanup]
    public void Clean()
    {
        // Un test fallito non deve lasciare nulla nel cestino dell'utente.
        if (Directory.Exists(Logs))
            foreach (var file in Directory.GetFiles(Logs))
                if (JobLog.Load(file) is { Job.Kind: JobKind.Recycle } log && log.Done.Any(s => File.Exists(s.Result) || Directory.Exists(s.Result))) Undo(log);
        temp.Dispose();
    }

    internal JobLog Run(FileJob job)
    {
        var log = JobLog.Create(Logs, job);
        OnSta(() => JobHost.Run(log.File, silent: true));
        return JobLog.Load(log.File)!;
    }

    static void OnSta(Action action)
    {
        Exception? error = null;
        var thread = new Thread(() => { try { action(); } catch (Exception e) { error = e; } });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        Assert.IsTrue(thread.Join(30_000), "l'operazione non finisce");
        if (error is not null) throw error;
    }

    internal static bool InBin(string path) => path.Contains("$Recycle.Bin", StringComparison.OrdinalIgnoreCase);

    /// <summary>Toglie dal cestino solo gli elementi dati, creati da questo test.</summary>
    internal static void DeleteFromBin(IReadOnlyList<string> paths) => OnSta(() =>
    {
        if (paths.Count == 0) return;
        var operation = (IFileOperation)new FileOperationObject();
        operation.SetOperationFlags(0x4 | 0x10 | 0x400);
        var items = ShellInterop.FindInRecycleBin(paths);
        Assert.HasCount(paths.Count, items);
        foreach (var item in items.Values) operation.DeleteItem(item, null);
        Assert.AreEqual(0, operation.PerformOperations());
    });

    internal JobLog Undo(JobLog log) => Run(new(JobKind.Undo, [], UndoOf: log.File));

    protected string At(string relative) => Path.Combine(temp.Path, relative);

    /// <summary>Tutto ciò che c'è sotto una cartella, con il contenuto dei file.</summary>
    protected string Tree(string relative) => string.Join(" ", Directory.EnumerateFileSystemEntries(At(relative), "*", SearchOption.AllDirectories)
        .Order(StringComparer.Ordinal).Select(p => Path.GetRelativePath(At(relative), p) + (File.Exists(p) ? "=" + File.ReadAllText(p) : @"\")));
}

[TestClass]
public class FileOperationsTests : OperationsTestBase
{
    static void AssertDone(JobLog log, params (string Source, string Result)[] steps)
    {
        Assert.AreEqual(new JobEnd(false, null), log.End);
        CollectionAssert.AreEqual(steps.Select(s => new JobStep(s.Source, s.Result)).ToArray(), log.Steps.ToArray());
    }

    /// <summary>Quando chiede "Sostituire?" Windows dà prima l'elemento per saltato, poi per copiato: conta l'ultimo esito.</summary>
    [TestMethod]
    [DataRow(true)]
    [DataRow(false)]
    public void OnlyTheLastOutcomeCounts(bool replaced)
    {
        var file = temp.File("a.txt");
        var steps = new List<JobStep>();
        var sink = new FileOperations.Sink(new(FileOperations.Act.Copy, file, temp.Path), steps.Add, [], null);
        sink.PostCopyItem(0, null!, null!, "", 0x00270005, null);
        if (replaced) sink.PostCopyItem(0, null!, null!, "", 0, ShellInterop.Item(file));
        sink.Finish();
        Assert.HasCount(1, steps);
        Assert.AreEqual(replaced, steps[0].Error is null);
    }

    [TestMethod]
    public void CopiesFilesAndFolders()
    {
        var file = temp.Text(@"da\è uno.txt", "1");
        temp.Text(@"da\cart\sub\due.txt", "2");
        temp.Folder("a");
        var log = Run(new(JobKind.Copy, [file, At(@"da\cart")], At("a")));
        AssertDone(log, (file, At(@"a\è uno.txt")), (At(@"da\cart"), At(@"a\cart")));
        Assert.AreEqual(@"cart\ cart\sub\ cart\sub\due.txt=2 è uno.txt=1", Tree("a"));
        Assert.AreEqual(Tree("a"), Tree("da"));
    }

    [TestMethod]
    public void MovesFilesAndFolders()
    {
        var file = temp.Text(@"da\uno.txt", "1");
        temp.Text(@"da\cart\due.txt", "2");
        temp.Folder("a");
        AssertDone(Run(new(JobKind.Move, [file, At(@"da\cart")], At("a"))), (file, At(@"a\uno.txt")), (At(@"da\cart"), At(@"a\cart")));
        Assert.AreEqual(@"cart\ cart\due.txt=2 uno.txt=1", Tree("a"));
        Assert.AreEqual("", Tree("da"));
    }

    [TestMethod]
    public void CopyingInPlaceMakesADuplicateAndMovingInPlaceDoesNothing()
    {
        var file = temp.Text(@"a\uno.txt", "1");
        AssertDone(Run(new(JobKind.Copy, [file], At("a"))), (file, At(@"a\uno - Copia.txt")));
        AssertDone(Run(new(JobKind.Move, [file], At(@"A\"))));
        Assert.AreEqual("uno - Copia.txt=1 uno.txt=1", Tree("a"));
    }

    [TestMethod]
    [DataRow("due è.txt"), DataRow("UNO.txt")]
    public void Renames(string name)
    {
        var file = temp.Text(@"a\uno.txt", "1");
        AssertDone(Run(new(JobKind.Rename, [file], Name: name)), (file, At($@"a\{name}")));
        Assert.AreEqual($"{name}=1", Tree("a"));
    }

    [TestMethod]
    public void CreatesFoldersAndFilesWithoutTouchingExistingOnes()
    {
        temp.Text(@"a\Nuova\dentro.txt", "x");
        AssertDone(Run(new(JobKind.NewFolder, [], At("a"), "Nuova")), (At(@"a\Nuova (2)"), At(@"a\Nuova (2)")));
        AssertDone(Run(new(JobKind.NewFile, [], At("a"), "Nota.txt")), (At(@"a\Nota.txt"), At(@"a\Nota.txt")));
        Assert.AreEqual(@"Nota.txt= Nuova\ Nuova (2)\ Nuova\dentro.txt=x", Tree("a"));
    }

    [TestMethod]
    public void RecyclesAndDeletes()
    {
        var (file, gone) = (temp.Text(@"a\uno.txt", "1"), temp.Text(@"a\due.txt", "2"));
        var log = Run(new(JobKind.Recycle, [file]));
        Assert.IsTrue(InBin(log.Steps.Single().Result!));
        AssertDone(Run(new(JobKind.Delete, [gone])), (gone, null!));
        Assert.AreEqual("", Tree("a"));
        Undo(log);
        Assert.AreEqual("uno.txt=1", Tree("a"));
    }

    [TestMethod]
    public void MergingOrReplacingIsNoticed()
    {
        temp.Text(@"da\cart\nuovo.txt", "nuovo");
        temp.Text(@"a\cart\mio.txt", "mio");
        var (file, _) = (temp.Text(@"da\uno.txt", "nuovo"), temp.Text(@"a\uno.txt", "mio"));
        var log = Run(new(JobKind.Copy, [At(@"da\cart"), file], At("a")));
        Assert.IsTrue(log.Steps.All(s => s.Existed));
        Assert.IsFalse(log.CanUndo(out var why));
        StringAssert.Contains(why, "unito o sostituito");
    }

    [TestMethod]
    public void LongPathsWork()
    {
        var deep = Path.Combine("a", new string('l', 100), new string('m', 100), new string('n', 100));
        var file = temp.Text(Path.Combine(deep, "uno.txt"), "1");
        temp.Folder("b");
        AssertDone(Run(new(JobKind.Copy, [file], At("b"))), (file, At(@"b\uno.txt")));
        var parent = At(Path.GetDirectoryName(deep)!);
        AssertDone(Run(new(JobKind.Move, [At(@"b\uno.txt")], parent)), (At(@"b\uno.txt"), Path.Combine(parent, "uno.txt")));
        AssertDone(Run(new(JobKind.Rename, [file], Name: "due.txt")), (file, At(Path.Combine(deep, "due.txt"))));
    }

    /// <summary>Con un percorso lunghissimo Windows salta il cestino, ed elimina per sempre anche i file che seguono.</summary>
    [TestMethod]
    public void WhatCannotBeRecycledStaysWhereItIs()
    {
        var deep = Path.Combine([temp.Path, .. Enumerable.Repeat(new string('s', 20), 25)]);
        var hard = temp.Text(Path.GetRelativePath(temp.Path, Path.Combine(deep, "difficile.txt")), "x");
        var (before, after) = (temp.Text("prima.txt", "x"), temp.Text("dopo.txt", "x"));
        var log = Run(new(JobKind.Recycle, [before, hard, after]));

        Assert.IsTrue(File.Exists(hard));
        CollectionAssert.AreEqual(new[] { hard }, log.Steps.Where(s => s.NoBin).Select(s => s.Source).ToArray(), string.Join("\n", log.Steps.Select(s => $"{Path.GetFileName(s.Source)} {s.NoBin} {s.Result?.Length} {s.Error}")));
        CollectionAssert.AreEqual(new[] { before, after }, log.Done.Select(s => s.Source).ToArray());
        Assert.IsTrue(log.Done.All(s => InBin(s.Result!)));
        Undo(log);
        Assert.IsTrue(File.Exists(before) && File.Exists(after));

        Run(new(JobKind.Recycle, [hard], PermanentOk: true));
        Assert.IsFalse(File.Exists(hard));
    }

    /// <summary>Per Windows "doc " e "doc" sono la stessa cosa: agirebbe su quello sbagliato.</summary>
    [TestMethod]
    [DataRow("doc "), DataRow("doc.")]
    public void ANameWindowsConfusesWithAnotherIsLeftAlone(string odd)
    {
        var (good, bad, target) = (temp.Text(@"t\doc", "buono"), At(@"t\" + odd), temp.Folder("a"));
        File.WriteAllText(@"\\?\" + bad, "strano");
        try
        {
            foreach (var job in new FileJob[] { new(JobKind.Rename, [bad], Name: "nuovo"), new(JobKind.Move, [bad], target), new(JobKind.Copy, [bad], target), new(JobKind.Recycle, [bad]), new(JobKind.Delete, [bad]) })
            {
                var log = Run(job);
                Assert.IsEmpty(log.Done.ToArray(), job.Kind.ToString());
                StringAssert.Contains(log.End!.Error, "spazio o con un punto");
                Assert.AreEqual("buono", File.ReadAllText(good));
                Assert.AreEqual("strano", File.ReadAllText(@"\\?\" + bad));
            }
        }
        finally { File.Delete(@"\\?\" + bad); }
    }

    [TestMethod]
    [DataRow(JobKind.Copy), DataRow(JobKind.Delete)]
    public void WhatIsMissingInsideAFolderIsSaid(JobKind kind)
    {
        var locked = temp.Text(@"t\foto\in uso.txt", "1");
        temp.Text(@"t\foto\altro.txt", "2");
        using (File.Open(locked, FileMode.Open, FileAccess.Read, FileShare.None))
        {
            var log = Run(new(kind, [At(@"t\foto")], kind == JobKind.Copy ? temp.Folder("a") : null));
            Assert.IsNotNull(log.End!.Error, log.Describe());
            if (kind == JobKind.Copy) StringAssert.Contains(log.Describe(), "1 elemento non è stato copiato");
        }
        Assert.IsTrue(File.Exists(locked));
    }

    /// <summary>Un file sparso: dichiara 4 TB senza occuparli, più di quanto il cestino accetti.</summary>
    [TestMethod]
    public void WhatIsTooBigForTheBinStaysWhereItIs()
    {
        var file = At("enorme.bin");
        using (var stream = File.Create(file))
        {
            const uint setSparse = 0x900C4;
            Assert.IsTrue(DeviceIoControl(stream.SafeFileHandle, setSparse, 0, 0, 0, 0, out _, 0));
            stream.SetLength(4L << 40);
        }
        var small = temp.Text("piccolo.txt", "1");
        var log = Run(new(JobKind.Recycle, [file, small]));
        Assert.IsTrue(File.Exists(file), "eliminato per sempre senza chiedere");
        Assert.IsTrue(log.Steps.Single(s => s.Source == file).NoBin);
        Assert.IsTrue(InBin(log.Steps.Single(s => s.Source == small).Result!));
        Undo(log);
        Assert.IsTrue(File.Exists(small));
    }

    [System.Runtime.InteropServices.DllImport("kernel32.dll")]
    static extern bool DeviceIoControl(Microsoft.Win32.SafeHandles.SafeFileHandle file, uint code, nint input, int inputLength, nint output, int outputLength, out int returned, nint overlapped);

    [TestMethod]
    public void ACopyThatCannotBeRecycledIsNotUndone()
    {
        var deep = Path.Combine([temp.Path, .. Enumerable.Repeat(new string('s', 20), 25)]);
        Directory.CreateDirectory(deep);
        var log = Run(new(JobKind.Copy, [temp.Text("uno.txt", "1")], deep));
        StringAssert.Contains(Undo(log).End!.Error, "non può andare nel cestino");
        Assert.IsTrue(File.Exists(Path.Combine(deep, "uno.txt")));
    }

    [TestMethod]
    public void AFileInUseStaysWhereItIs()
    {
        var file = temp.Text(@"da\uno.txt", "1");
        temp.Folder("a");
        using (File.Open(file, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
        {
            var log = Run(new(JobKind.Move, [file], At("a")));
            Assert.IsTrue(log.End!.Aborted);
            StringAssert.StartsWith(log.End.Error, "Un file è in uso");
            Assert.IsEmpty(log.Done);
        }
        Assert.AreEqual("uno.txt=1", Tree("da"));
        Assert.AreEqual("", Tree("a"));
    }

    [TestMethod]
    public void WithoutPermissionNothingChanges()
    {
        var file = temp.Text(@"da\uno.txt", "1");
        var target = new DirectoryInfo(temp.Folder("a"));
        var deny = new FileSystemAccessRule(WindowsIdentity.GetCurrent().User!, FileSystemRights.CreateFiles | FileSystemRights.CreateDirectories, AccessControlType.Deny);
        var rules = target.GetAccessControl();
        rules.AddAccessRule(deny);
        target.SetAccessControl(rules);
        try
        {
            var log = Run(new(JobKind.Move, [file], target.FullName));
            Assert.IsTrue(log.End!.Aborted);
            Assert.IsNotNull(log.End.Error);
            Assert.AreEqual("uno.txt=1", Tree("da"));
        }
        finally { rules.RemoveAccessRule(deny); target.SetAccessControl(rules); }
    }

    [TestMethod]
    public void ImpossibleRequestsChangeNothing()
    {
        temp.Text(@"a\cart\uno.txt", "1");
        Assert.AreEqual("Una cartella non può andare dentro se stessa.", Run(new(JobKind.Move, [At("a")], At(@"a\cart"))).End!.Error);
        Assert.AreEqual("Una cartella non può andare dentro se stessa.", Run(new(JobKind.Copy, [At("a")], At("a"))).End!.Error);
        Assert.AreEqual("La cartella «manca» non esiste più.", Run(new(JobKind.Copy, [At(@"a\cart")], At("manca"))).End!.Error);
        Assert.AreEqual("Questo nome non è valido.", Run(new(JobKind.Rename, [At(@"a\cart")], Name: "a?b")).End!.Error);
        Assert.AreEqual(@"cart\ cart\uno.txt=1", Tree("a"));
    }

    [TestMethod]
    public void OneMissingFileDoesNotStopTheOthers()
    {
        var file = temp.Text(@"da\uno.txt", "1");
        temp.Folder("a");
        var log = Run(new(JobKind.Move, [At(@"da\sparito.txt"), file], At("a")));
        Assert.AreEqual("uno.txt=1", Tree("a"));
        Assert.AreEqual("L'elemento non esiste più.", log.End!.Error);
        Assert.IsTrue(log.CanUndo(out _));
        Undo(log);
        Assert.AreEqual("uno.txt=1", Tree("da"));
    }
}

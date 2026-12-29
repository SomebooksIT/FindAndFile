using Scatto.Core;

namespace Scatto.Tests;

[TestClass]
public class UndoTests : OperationsTestBase
{
    void AssertUndone(JobLog log, string folder, string expected)
    {
        var undo = Undo(log);
        Assert.AreEqual(new JobEnd(false, null), undo.End);
        Assert.AreEqual(expected, Tree(folder));
        Assert.IsFalse(File.Exists(log.File), "annullata una volta, non si ripropone");
        // Le copie annullate sono nel cestino: si tolgono da lì, sono solo di questo test.
        DeleteFromBin([.. undo.Done.Select(s => s.Result!).Where(InBin)]);
    }

    void AssertRefused(JobLog log, string reason, string folder)
    {
        var before = Tree(folder);
        var undo = Undo(log);
        Assert.IsTrue(undo.End!.Aborted);
        StringAssert.Contains(undo.End.Error, reason);
        Assert.IsEmpty(undo.Steps);
        Assert.AreEqual(before, Tree(folder));
        Assert.IsTrue(File.Exists(log.File));
    }

    [TestMethod]
    public void MoveAndRenameGoBack()
    {
        var file = temp.Text(@"t\da\uno.txt", "1");
        temp.Text(@"t\da\cart\due.txt", "2");
        temp.Folder(@"t\a");
        var before = Tree("t");
        AssertUndone(Run(new(JobKind.Move, [file, At(@"t\da\cart")], At(@"t\a"))), "t", before);
        AssertUndone(Run(new(JobKind.Rename, [At(@"t\da\cart")], Name: "Cart")), "t", before);
        AssertUndone(Run(new(JobKind.Rename, [file], Name: "altro.txt")), "t", before);
    }

    [TestMethod]
    public void CopiesAndNewItemsGoToTheBin()
    {
        temp.Text(@"t\da\cart\due.txt", "2");
        temp.Folder(@"t\a");
        var before = Tree("t");
        AssertUndone(Run(new(JobKind.Copy, [At(@"t\da\cart")], At(@"t\a"))), "t", before);
        AssertUndone(Run(new(JobKind.NewFolder, [], At(@"t\a"), "Nuova")), "t", before);
        AssertUndone(Run(new(JobKind.NewFile, [], At(@"t\a"), "Nota.txt")), "t", before);
    }

    [TestMethod]
    public void RecycledItemsComeBack()
    {
        temp.Text(@"t\cart\due.txt", "2");
        var file = temp.Text(@"t\uno.txt", "1");
        var before = Tree("t");
        AssertUndone(Run(new(JobKind.Recycle, [file, At(@"t\cart")])), "t", before);
    }

    [TestMethod]
    public void ACopyTheUserWorkedOnIsNeverDeleted()
    {
        temp.Text(@"da\cart\due.txt", "2");
        temp.Folder("a");
        var added = Run(new(JobKind.Copy, [At(@"da\cart")], At("a")));
        temp.Text(@"a\cart\sub\mio.txt", "mio");
        AssertRefused(added, "è cambiato dopo l'operazione", "a");

        var edited = Run(new(JobKind.Copy, [At(@"da\cart\due.txt")], At("a")));
        temp.Text(@"a\due.txt", "due e altro");
        AssertRefused(edited, "è cambiato dopo l'operazione", "a");

        var used = Run(new(JobKind.NewFolder, [], At("a"), "Nuova"));
        temp.Text(@"a\Nuova\mio.txt", "mio");
        AssertRefused(used, "è cambiato dopo l'operazione", "a");
    }

    [TestMethod]
    public void AMovedFolderGoesBackWithWhatWasAdded()
    {
        temp.Text(@"t\da\cart\due.txt", "2");
        temp.Folder(@"t\a");
        var log = Run(new(JobKind.Move, [At(@"t\da\cart")], At(@"t\a")));
        temp.Text(@"t\a\cart\mio.txt", "mio");
        AssertUndone(log, "t", @"a\ da\ da\cart\ da\cart\due.txt=2 da\cart\mio.txt=mio");
    }

    [TestMethod]
    public void IfOneThingIsWrongNothingIsTouched()
    {
        var (one, two) = (temp.Text(@"t\da\uno.txt", "1"), temp.Text(@"t\da\due.txt", "2"));
        temp.Folder(@"t\a");
        var log = Run(new(JobKind.Move, [one, two], At(@"t\a")));
        temp.Text(@"t\da\uno.txt", "un altro");
        AssertRefused(log, "c'è già un altro «uno.txt»", "t");
        File.Delete(one);
        temp.Text(@"t\a\due.txt", "modificato");
        AssertRefused(log, "«due.txt» è cambiato", "t");
        File.Delete(At(@"t\a\due.txt"));
        AssertRefused(log, "«due.txt» non è più dove", "t");
    }

    [TestMethod]
    public void AMissingOriginalFolderIsSaid()
    {
        var file = temp.Text(@"t\da\uno.txt", "1");
        temp.Folder(@"t\a");
        var log = Run(new(JobKind.Move, [file], At(@"t\a")));
        Directory.Delete(At(@"t\da"));
        AssertRefused(log, "non c'è più", "t");
    }

    [TestMethod]
    public void AMergedFolderIsNeverUndone()
    {
        temp.Text(@"da\cart\nuovo.txt", "n");
        temp.Text(@"a\cart\mio.txt", "mio");
        AssertRefused(Run(new(JobKind.Copy, [At(@"da\cart")], At("a"))), "unito o sostituito", "a");
    }

    [TestMethod]
    public void PermanentDeletionCannotBeUndone()
    {
        var log = Run(new(JobKind.Delete, [temp.Text(@"a\uno.txt", "1")]));
        Assert.IsFalse(log.CanUndo(out var why));
        Assert.AreEqual("Un'eliminazione definitiva non si può annullare.", why);
    }

    [TestMethod]
    public void WhatDidNotGoThroughTheBinIsSaid()
    {
        var log = JobLog.Create(Logs, new(JobKind.Recycle, [@"C:\x"]));
        log.Add(new(@"C:\x", null)); // come un file OneDrive solo online
        Assert.IsFalse(log.CanUndo(out var why));
        StringAssert.Contains(why, "cestino di OneDrive");
    }

    [TestMethod]
    public void SeveralOperationsAreUndoneInReverse()
    {
        var file = temp.Text(@"t\da\uno.txt", "1");
        temp.Folder(@"t\a");
        var before = Tree("t");
        var move = Run(new(JobKind.Move, [file], At(@"t\a")));
        var rename = Run(new(JobKind.Rename, [At(@"t\a\uno.txt")], Name: "due.txt"));
        AssertRefused(move, "non è più dove", "t");
        AssertUndone(rename, "t", @"a\ a\uno.txt=1 da\");
        AssertUndone(move, "t", before);
    }

    [TestMethod]
    public void AnInterruptedLogIsStillReadable()
    {
        var file = temp.Text(@"t\da\uno.txt", "1");
        temp.Folder(@"t\a");
        var log = Run(new(JobKind.Move, [file], At(@"t\a")));
        var lines = File.ReadAllLines(log.File);
        File.WriteAllText(log.File, string.Join('\n', lines[..2]) + "\n{\"Prints\":{\"C:");
        var cut = JobLog.Load(log.File)!;
        Assert.IsNull(cut.End);
        Assert.HasCount(1, cut.Steps);
        Assert.IsFalse(cut.CanUndo(out var why));
        StringAssert.Contains(why, "interrotta di colpo");
        File.WriteAllText(log.File, "{\"Jo");
        Assert.IsNull(JobLog.Load(log.File));
    }

    [TestMethod]
    public void AFinishedJobIsNotRunTwice()
    {
        var log = Run(new(JobKind.Copy, [temp.Text(@"da\uno.txt", "1")], temp.Folder("a")));
        var steps = log.Steps.Count;
        JobHost.Run(log.File, silent: true);
        Assert.HasCount(steps, JobLog.Load(log.File)!.Steps);
        Assert.AreEqual("uno.txt=1", Tree("a"));
    }
}

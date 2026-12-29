using System.Reflection.PortableExecutable;
using System.Windows;
using Microsoft.Win32;
using Scatto.Core;

namespace Scatto.Tests;

[TestClass]
public class DropRulesTests
{
    [TestMethod]
    [DataRow(@"C:\a\x.txt", @"C:\b", false, false, true, JobKind.Move, DisplayName = "stesso disco: sposta")]
    [DataRow(@"C:\a\x.txt", @"D:\b", false, false, true, JobKind.Copy, DisplayName = "altro disco: copia")]
    [DataRow(@"C:\a\x.txt", @"C:\b", true, false, true, JobKind.Copy, DisplayName = "Ctrl: copia")]
    [DataRow(@"C:\a\x.txt", @"D:\b", false, true, true, JobKind.Move, DisplayName = "Maiusc: sposta")]
    [DataRow(@"C:\a\x.txt", @"C:\b", false, false, false, JobKind.Copy, DisplayName = "solo copia permessa")]
    [DataRow(@"C:\a\x.txt", @"C:\b", false, true, false, JobKind.Copy, DisplayName = "Maiusc, ma solo copia permessa")]
    [DataRow(@"C:\a\x.txt", @"c:\A", false, false, true, null, DisplayName = "già lì")]
    [DataRow(@"C:\a\x.txt", @"C:\a", true, false, true, JobKind.Copy, DisplayName = "Ctrl nella stessa cartella: duplica")]
    [DataRow(@"C:\x.txt", @"C:\", false, false, true, null, DisplayName = "già nella radice")]
    [DataRow(@"C:\a", @"C:\a\dentro", false, false, true, null, DisplayName = "cartella in se stessa")]
    [DataRow(@"C:\a", @"C:\a", true, false, true, null, DisplayName = "cartella su se stessa")]
    [DataRow(@"\\nas\foto\x.jpg", @"\\nas\foto\altra", false, false, true, JobKind.Move, DisplayName = "stessa condivisione")]
    [DataRow(@"\\nas\foto\x.jpg", @"C:\b", false, false, true, JobKind.Copy, DisplayName = "dalla rete")]
    [DataRow(@"C:\a\x.txt", null, false, false, true, null, DisplayName = "nessuna cartella")]
    public void FollowsTheRulesOfExplorer(string source, string? target, bool ctrl, bool shift, bool canMove, JobKind? expected) =>
        Assert.AreEqual(expected, DropRules.Decide([source], target, ctrl, shift, canMove));

    [TestMethod]
    public void FilesFromTwoDisksAreCopiedTogether() => Assert.AreEqual(JobKind.Copy, DropRules.Decide([@"C:\a\x", @"D:\a\y"], @"C:\b", false, false));

    [TestMethod]
    public void NothingToDrop() => Assert.IsNull(DropRules.Decide([], @"C:\b", false, false));

    [TestMethod]
    public void SaysWhatWillHappen()
    {
        Assert.AreEqual("Rilascia per spostare l'elemento in «Fatture». Tieni premuto Ctrl per copiare.", DropRules.Describe(JobKind.Move, 1, @"C:\Fatture"));
        Assert.AreEqual("Rilascia per copiare 1.200 elementi in «Fatture».", DropRules.Describe(JobKind.Copy, 1200, @"C:\Fatture"));
    }
}

[TestClass]
public class AutostartTests
{
    const string Key = @"Software\Scatto.Test";
    [TestCleanup] public void Clean() => Registry.CurrentUser.DeleteSubKeyTree(Key, throwOnMissingSubKey: false);

    [TestMethod]
    public void TurnsOnAndOff()
    {
        var autostart = new Autostart(@"C:\con spazi\FindAndFile.exe", Key);
        Assert.IsFalse(autostart.IsOn);
        autostart.IsOn = false; // già spento: nessun errore
        autostart.IsOn = true;
        Assert.IsTrue(autostart.IsOn);
        using (var key = Registry.CurrentUser.OpenSubKey(Key)) Assert.AreEqual(@"""C:\con spazi\FindAndFile.exe"" --nascosto", key!.GetValue("FindAndFile"));
        Assert.IsFalse(new Autostart(@"C:\altrove\FindAndFile.exe", Key).IsOn, "spostata l'app, l'avvio va riattivato");
        autostart.IsOn = false;
        Assert.IsFalse(autostart.IsOn);
    }
}

[TestClass]
public class FileDataTests
{
    [TestMethod]
    public Task CutAndCopyAreToldApart() => TestUi.Ui.InvokeAsync(() =>
    {
        string[] paths = [@"C:\a\perché.txt", @"C:\b"];
        Assert.IsTrue(FileData.Read(FileData.Create(paths, cut: true)).Cut);
        var (read, cut) = FileData.Read(FileData.Create(paths, cut: false));
        Assert.IsFalse(cut);
        CollectionAssert.AreEqual(paths, read.ToArray());
        Assert.IsEmpty(FileData.Read(new DataObject("testo")).Paths);
        Assert.IsEmpty(FileData.Read(null).Paths);
    }).Task;
}

[TestClass, DoNotParallelize]
public class ShellMenuTests
{
    [TestMethod]
    public Task OffersTheCommandsOfWindows() => TestUi.Ui.InvokeAsync(() =>
    {
        using var folder = new TempFolder();
        string[] files = [folder.Text("a.txt", "a"), folder.Text("b.txt", "b")];
        using (var menu = ShellMenu.For(0, files))
        {
            var verbs = menu!.Verbs().Select(v => v.ToLowerInvariant()).ToArray();
            foreach (var verb in new[] { "cut", "copy", "delete", "rename", "properties" }) CollectionAssert.Contains(verbs, verb);
        }
        using (var menu = ShellMenu.For(0, [folder.Path])) CollectionAssert.Contains(menu!.Verbs().ToArray(), "properties");
        Assert.IsNull(ShellMenu.For(0, [files[0], folder.Path]), "cartelle diverse");
        Assert.IsNull(ShellMenu.For(0, [Path.Combine(folder.Path, "manca")]));
    }).Task;

    /// <summary>Con la protezione CET, un'estensione di Windows scritta per .NET Framework chiude Scatto di colpo (per esempio da "Proprietà").</summary>
    [TestMethod]
    public void ExtensionsOfOtherProgramsMayLoad()
    {
        using var exe = new PEReader(File.OpenRead(Path.Combine(AppContext.BaseDirectory, "FindAndFile.exe")));
        const int extendedCharacteristics = 20;
        foreach (var entry in exe.ReadDebugDirectory().Where(d => (int)d.Type == extendedCharacteristics))
            Assert.AreEqual(0, exe.GetSectionData(entry.DataRelativeVirtualAddress).GetReader().ReadInt32() & 1, "CET attiva");
    }
}

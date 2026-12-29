using Scatto.Core;

namespace Scatto.Tests;

[TestClass]
public class DisksTests
{
    const long GB = 1L << 30;

    [TestMethod]
    public void SaysHowMuchIsUsedAndFree()
    {
        var space = new DiskSpace(476 * GB, 171 * GB);
        Assert.AreEqual("305 GB occupati · 171 GB liberi · 476 GB in tutto", space.Describe());
        Assert.AreEqual(64.1, space.UsedPercent, 0.05);
        Assert.AreEqual(0, new DiskSpace(0, 0).UsedPercent, "un disco che dice di essere grande zero");
    }

    /// <summary>La stessa soglia con cui Esplora file colora di rosso la barra.</summary>
    [TestMethod]
    public void WarnsWhenLessThanATenthIsFree()
    {
        Assert.IsTrue(new DiskSpace(100 * GB, 9 * GB).AlmostFull);
        Assert.IsFalse(new DiskSpace(100 * GB, 10 * GB).AlmostFull);
    }

    [TestMethod]
    public void ReadsARealDiskAndSurvivesAMissingOne()
    {
        var space = DiskSpace.Read(Path.GetPathRoot(Environment.SystemDirectory)!);
        Assert.IsNotNull(space);
        Assert.IsTrue(space.Free > 0 && space.Free < space.Total);
        var missing = Enumerable.Range('A', 26).Select(c => $@"{(char)c}:\").First(d => !Directory.GetLogicalDrives().Contains(d));
        Assert.IsNull(DiskSpace.Read(missing));
    }

    [TestMethod]
    public void HeaviestComeFirstAndTheRestIsAddedUp()
    {
        var sizes = new Dictionary<string, long> { ["piccola"] = 10, ["Users"] = 200, ["Windows"] = 50, ["vuota"] = 0, ["foto"] = Entry.OnlyOnline, ["altra"] = 30 };
        var rows = Disks.Heaviest(@"C:\", sizes, looseFiles: 100, max: 3);

        CollectionAssert.AreEqual(new[] { "Users", "File fuori dalle cartelle", "Windows", "Tutto il resto" }, rows.Select(r => r.Name).ToArray());
        CollectionAssert.AreEqual(new long[] { 200, 100, 50, 40 }, rows.Select(r => r.Size).ToArray());
        CollectionAssert.AreEqual(new[] { @"C:\Users", @"C:\", @"C:\Windows", null }, rows.Select(r => r.Path).ToArray());
        CollectionAssert.AreEqual(new double[] { 100, 50, 25, 20 }, rows.Select(r => r.Percent).ToArray(), "la barra più lunga è la prima");
    }

    [TestMethod]
    public void AFewSmallFoldersCanOutweighTheFirst()
    {
        var sizes = Enumerable.Range(0, 9).ToDictionary(i => "c" + i, _ => 10L);
        var rows = Disks.Heaviest(@"D:\", sizes, 0, max: 3);
        Assert.AreEqual(100, rows[^1].Percent, "nessuna barra oltre il bordo");
        Assert.AreEqual(60, rows[^1].Size);
    }

    [TestMethod]
    public void TheRecycleBinHasItsName()
    {
        var bin = Disks.Heaviest(@"C:\", new Dictionary<string, long> { ["$RECYCLE.BIN"] = 5 }, 0, 3).Single();
        Assert.AreEqual("Cestino", bin.Name);
        Assert.AreEqual(@"C:\$RECYCLE.BIN", bin.Path);
    }

    /// <summary>Senza i pesi, i soli file sciolti sembrerebbero tutto ciò che c'è.</summary>
    [TestMethod]
    public void WithoutWeightsThereIsNothingToShow() => Assert.IsEmpty(Disks.Heaviest(@"C:\", new Dictionary<string, long>(), 100, 3));

    [TestMethod]
    public void AddsUpTheFilesOutsideFolders()
    {
        using var folder = new TempFolder();
        folder.Text("a.txt", "12345");
        File.SetAttributes(folder.Text("b.sys", "123"), FileAttributes.Hidden | FileAttributes.System);
        folder.Text(@"dentro\c.txt", "1234567");
        Assert.AreEqual(8, Disks.LooseFiles(folder.Path), "come pagefile.sys, che è nascosto; non ciò che sta nelle cartelle");
        Assert.AreEqual(0, Disks.LooseFiles(folder.Path + @"\manca"));
    }

    [TestMethod]
    public void SaysHowTheDiskIsWithoutInventing()
    {
        Assert.AreEqual("Lexar · SSD · Windows non segnala problemi", new DiskHealth("Lexar", 4, 0).Describe());
        Assert.IsFalse(new DiskHealth("Lexar", 4, 0).IsAtRisk);
        StringAssert.Contains(new DiskHealth("Vecchio", 3, 2).Describe(), "Vecchio · disco rigido · Windows segnala un guasto");
        Assert.IsTrue(new DiskHealth("Vecchio", 3, 1).IsAtRisk);
        Assert.IsTrue(new DiskHealth("Vecchio", 3, 2).IsAtRisk);
        Assert.AreEqual("Chiavetta", new DiskHealth("Chiavetta", 0, 5).Describe(), "stato sconosciuto: non si dice che va bene");
    }
}

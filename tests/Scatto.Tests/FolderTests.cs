using System.Diagnostics;
using System.Security.AccessControl;
using System.Security.Principal;
using Scatto.Core;

namespace Scatto.Tests;

[TestClass]
public class FolderTests
{
    static readonly DateTime Now = new(2026, 12, 28, 18, 0, 0);

    static Entry File(long size = 0, DateTime modified = default, FileAttributes attributes = FileAttributes.Normal) =>
        new(@"C:\x.txt", "x.txt", false, size, modified, attributes);

    static async Task<string[]> Sorted(string folder, SortColumn column, bool descending) =>
        [.. (await FolderReader.ReadAsync(folder, true, default)).Order(EntryOrder.By(column, descending)).Select(e => e.Name)];

    [TestMethod]
    public async Task FoldersComeFirstAndNumbersSortNaturally()
    {
        using var temp = new TempFolder();
        temp.File("a10.txt"); temp.File("a2.txt"); temp.Folder("b");

        CollectionAssert.AreEqual(new[] { "b", "a2.txt", "a10.txt" }, await Sorted(temp.Path, SortColumn.Name, false));
        CollectionAssert.AreEqual(new[] { "b", "a10.txt", "a2.txt" }, await Sorted(temp.Path, SortColumn.Name, true));
    }

    [TestMethod]
    public async Task SortsBySizeTypeAndDate()
    {
        using var temp = new TempFolder();
        System.IO.File.SetLastWriteTime(temp.File("a.txt", 30), Now.AddDays(-1));
        System.IO.File.SetLastWriteTime(temp.File("b.csv", 10), Now);
        System.IO.File.SetLastWriteTime(temp.File("c.pdf", 20), Now.AddDays(-2));

        CollectionAssert.AreEqual(new[] { "b.csv", "c.pdf", "a.txt" }, await Sorted(temp.Path, SortColumn.Size, false));
        CollectionAssert.AreEqual(new[] { "b.csv", "c.pdf", "a.txt" }, await Sorted(temp.Path, SortColumn.Type, false));
        CollectionAssert.AreEqual(new[] { "b.csv", "a.txt", "c.pdf" }, await Sorted(temp.Path, SortColumn.Modified, true));
    }

    [TestMethod]
    [DataRow(0L, "0 byte")]
    [DataRow(310L * 1024, "310 KB")]
    [DataRow(2L * 1024 * 1024, "2 MB")]
    [DataRow(1_288_490_189L, "1,2 GB")]
    public void SizeTextIsReadable(long size, string expected) => Assert.AreEqual(expected, File(size).SizeText);

    [TestMethod]
    public void FoldersHaveNoSizeText() =>
        Assert.AreEqual("", new Entry(@"C:\d", "d", true, -1, Now, FileAttributes.Directory).SizeText);

    [TestMethod]
    [DataRow("2026-12-28T14:32", "oggi 14:32")]
    [DataRow("2026-12-27T09:10", "ieri 09:10")]
    [DataRow("2026-09-12T00:00", "12/09/2026")]
    public void DateTextIsReadable(string modified, string expected) =>
        Assert.AreEqual(expected, File(modified: DateTime.Parse(modified)).DateText(Now));

    [TestMethod]
    [DataRow(0x400000)] // RecallOnDataAccess
    [DataRow(0x40000)]  // RecallOnOpen
    [DataRow(0x1000)]   // Offline
    public void CloudOnlyFilesAreRecognized(int attributes)
    {
        Assert.IsTrue(File(attributes: (FileAttributes)attributes).IsCloudOnly);
        Assert.IsFalse(File().IsCloudOnly);
    }

    [TestMethod]
    public async Task HiddenFilesFollowTheSettingAndSystemOnesNeverShow()
    {
        using var temp = new TempFolder();
        System.IO.File.SetAttributes(temp.File("nascosto.txt"), FileAttributes.Hidden);
        System.IO.File.SetAttributes(temp.File("sistema.txt"), FileAttributes.Hidden | FileAttributes.System);

        Assert.IsEmpty(await FolderReader.ReadAsync(temp.Path, false, default));
        Assert.AreEqual("nascosto.txt", (await FolderReader.ReadAsync(temp.Path, true, default)).Single().Name);
    }

    [TestMethod]
    public async Task JunctionsAreListedAsFolders()
    {
        using var temp = new TempFolder();
        temp.Junction("giunzione", temp.Folder("vera"));

        Assert.IsTrue((await FolderReader.ReadAsync(temp.Path, true, default)).Single(e => e.Name == "giunzione").IsFolder);
    }

    [TestMethod]
    public async Task PathsLongerThan260CharactersWork()
    {
        using var temp = new TempFolder();
        var deep = string.Join('\\', Enumerable.Repeat(new string('d', 50), 6));
        var file = temp.File(deep + @"\lungo.txt");

        Assert.IsGreaterThan(260, file.Length);
        Assert.AreEqual(file, (await FolderReader.ReadAsync(Path.GetDirectoryName(file)!, true, default)).Single().Path);
    }

    [TestMethod]
    public async Task DeniedFolderThrowsInsteadOfLookingEmpty()
    {
        using var temp = new TempFolder();
        var folder = new DirectoryInfo(temp.Folder("negata"));
        var rule = new FileSystemAccessRule(WindowsIdentity.GetCurrent().User!, FileSystemRights.ListDirectory, AccessControlType.Deny);
        var security = folder.GetAccessControl();
        security.AddAccessRule(rule);
        folder.SetAccessControl(security);
        try
        {
            await Assert.ThrowsExactlyAsync<UnauthorizedAccessException>(() => FolderReader.ReadAsync(folder.FullName, true, default));
        }
        finally
        {
            security.RemoveAccessRule(rule);
            folder.SetAccessControl(security);
        }
    }

    [TestMethod]
    public async Task ThousandFilesLoadWithin100Milliseconds()
    {
        using var temp = new TempFolder();
        for (var i = 0; i < 1000; i++) temp.File($"file {i}.txt");
        await Sorted(temp.Path, SortColumn.Name, false);

        var watch = Stopwatch.StartNew();
        await Sorted(temp.Path, SortColumn.Name, false);
        Assert.IsLessThan(100, watch.ElapsedMilliseconds);
    }
}

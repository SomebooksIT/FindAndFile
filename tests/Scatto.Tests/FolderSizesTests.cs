using System.Text;
using Scatto.Core;

namespace Scatto.Tests;

[TestClass]
public class FolderSizesTests
{
    const int Local = 0x20, Online = 0x501620;

    /// <summary>Una risposta di Everything con cartella, dimensione e attributi di ogni file.</summary>
    static byte[] Reply(params (string Folder, long Size, int Attributes)[] files)
    {
        var (items, offsets) = (new MemoryStream(), new List<int>());
        var writer = new BinaryWriter(items);
        foreach (var (folder, size, attributes) in files)
        {
            offsets.Add(20 + files.Length * 8 + (int)items.Position);
            writer.Write(folder.Length);
            writer.Write(Encoding.Unicode.GetBytes(folder + "\0"));
            writer.Write(size);
            writer.Write(attributes);
        }
        var reply = new MemoryStream();
        writer = new BinaryWriter(reply);
        foreach (var header in new[] { files.Length, files.Length, 0, 0x112, 1 }) writer.Write(header);
        foreach (var offset in offsets) { writer.Write(0); writer.Write(offset); }
        writer.Write(items.ToArray());
        return reply.ToArray();
    }

    static Task<IReadOnlyDictionary<string, long>> Read(string folder, params byte[]?[] replies)
    {
        var next = 0;
        return FolderSizes.ReadAsync(folder, (_, _, _) => Task.FromResult(next < replies.Length ? replies[next++] : Reply()));
    }

    [TestMethod]
    public async Task AddsUpEverythingBelowEachFolder()
    {
        var sizes = await Read(@"C:\x", Reply((@"C:\x\a", 5, Local), (@"C:\x\a\b\c", 7, Local), (@"C:\X\A", 1, Local), (@"C:\x\d", 0, Local), (@"C:\x", 100, Local)));

        Assert.AreEqual(13, sizes["a"]);
        Assert.AreEqual(0, sizes["d"]);
        Assert.HasCount(2, sizes, "i file sciolti non sono una cartella");
    }

    [TestMethod]
    public async Task ADriveIsAFolderToo() => Assert.AreEqual(5, (await Read(@"C:\", Reply((@"C:\x\a", 5, Local), (@"C:", 9, Local)))).Single().Value);

    /// <summary>Everything può ignorare gli accenti: "perché" troverebbe anche "perche".</summary>
    [TestMethod]
    public async Task ASimilarPathDoesNotCount() => Assert.IsEmpty(await Read(@"C:\perché", Reply((@"C:\perche\a", 5, Local))));

    [TestMethod]
    public async Task OnlineFilesDoNotWeigh()
    {
        var sizes = await Read(@"C:\x", Reply((@"C:\x\foto", 5, Online), (@"C:\x\misti", 5, Online), (@"C:\x\misti", 2, Local), (@"C:\x\misti", 5, Online)));

        Assert.AreEqual(Entry.OnlyOnline, sizes["foto"]);
        Assert.AreEqual(2, sizes["misti"]);
    }

    [TestMethod]
    public async Task AsksBlockAfterBlockUntilTheEnd()
    {
        var asked = new List<(string, int)>();
        var sizes = await FolderSizes.ReadAsync(@"C:\x", (text, start, max) =>
        {
            asked.Add((text, start));
            return Task.FromResult<byte[]?>(Reply([.. Enumerable.Repeat((@"C:\x\a", 1L, Local), start == 0 ? max : 3)]));
        });

        CollectionAssert.AreEqual(new[] { ("\"C:\\x\\\" file:", 0), ("\"C:\\x\\\" file:", FolderSizes.Block) }, asked);
        Assert.AreEqual(FolderSizes.Block + 3, sizes["a"]);
    }

    /// <summary>Un peso parziale sembrerebbe vero.</summary>
    [TestMethod]
    public async Task IfEverythingStopsHalfwayNothingIsShown()
    {
        var full = Reply([.. Enumerable.Repeat((@"C:\x\a", 1L, Local), FolderSizes.Block)]);
        Assert.IsEmpty(await Read(@"C:\x", full, null));
    }

    [TestMethod]
    public async Task TruncatedAnswerIsRejected()
    {
        var full = Reply((@"C:\x\a", 5, Local));
        foreach (var length in new[] { 0, 10, 24, 35, full.Length - 1 })
            await Assert.ThrowsExactlyAsync<InvalidDataException>(() => Read(@"C:\x", full[..length]));
    }

    [TestMethod]
    [DataRow(-1L, "")]
    [DataRow(Entry.OnlyOnline, "solo online")]
    [DataRow(1_288_490_189L, "1,2 GB")]
    public void AFolderShowsItsWeight(long size, string text) =>
        Assert.AreEqual(text, new Entry(@"C:\x", "x", true, size, default, FileAttributes.Directory).SizeText);
}

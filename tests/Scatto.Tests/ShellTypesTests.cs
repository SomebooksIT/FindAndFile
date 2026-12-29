using Scatto.Core;

namespace Scatto.Tests;

[TestClass]
public class ShellTypesTests
{
    static Entry Item(string path, bool folder = false) => new(path, Path.GetFileName(path), folder, 0, default, default);

    [TestMethod]
    public async Task OneIconPerExtensionWithoutTouchingTheFile()
    {
        // I percorsi non esistono: se il file venisse aperto, non ci sarebbe un tipo.
        var a = await ShellTypes.GetAsync(Item(@"Z:\manca\a.txt"));
        var b = await ShellTypes.GetAsync(Item(@"Z:\manca\B.TXT"));

        Assert.AreSame(a, b);
        Assert.IsNotNull(a.Icon);
        Assert.IsTrue(a.Icon.IsFrozen);
        Assert.AreNotEqual("", a.Name);
    }

    [TestMethod]
    public async Task FoldersHaveTheirOwnType()
    {
        var folder = await ShellTypes.GetAsync(Item(@"Z:\manca\foto.txt", folder: true));
        Assert.AreNotEqual((await ShellTypes.GetAsync(Item(@"Z:\a.txt"))).Name, folder.Name);
    }
}

using Scatto.Core;

namespace Scatto.Tests;

[TestClass]
public class SessionTests
{
    static readonly string Home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
    readonly TempFolder temp = new();
    string SessionFile => Path.Combine(temp.Path, "dati", "session.json");

    [TestCleanup] public void Cleanup() => temp.Dispose();

    [TestMethod]
    public void SavedStateComesBack()
    {
        Session.Save(SessionFile, new([new(@"C:\à", @"\\nas\foto", true, false), new(@"D:\", @"C:\", false, true)], 1, [@"C:\Progetti"]));
        var state = Session.Load(SessionFile);

        CollectionAssert.AreEqual(new TabState[] { new(@"C:\à", @"\\nas\foto", true, false), new(@"D:\", @"C:\", false, true) }, state.Tabs.ToArray());
        Assert.AreEqual(1, state.Active);
        CollectionAssert.AreEqual(new[] { @"C:\Progetti" }, state.Favorites.ToArray());
        CollectionAssert.AreEqual(new[] { SessionFile }, Directory.GetFiles(Path.GetDirectoryName(SessionFile)!)); // nessun file temporaneo rimasto
    }

    [TestMethod]
    public void FirstRunOpensTheUserFolderWithUsefulFavorites()
    {
        var state = Session.Load(SessionFile);

        Assert.AreEqual(new TabState(Home, Home, true, false), state.Tabs.Single());
        CollectionAssert.AreEqual(new[]
        {
            Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory),
            Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments),
            Path.Combine(Home, "Downloads"),
        }, state.Favorites.ToArray());
    }

    [TestMethod]
    [DataRow("non è json")]
    [DataRow("null")]
    [DataRow("""{"Tabs":null,"Active":0,"Favorites":null}""")]
    [DataRow("""{"Tabs":[],"Active":0,"Favorites":[]}""")]
    [DataRow("""{"Tabs":[null],"Active":0,"Favorites":[]}""")]
    [DataRow("""{"Tabs":[{"Left":null,"Right":null}],"Active":0,"Favorites":[]}""")]
    public void DamagedFileIsKeptAsideAndReplacedByTheDefault(string content)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(SessionFile)!);
        File.WriteAllText(SessionFile, content);

        Assert.AreEqual(Home, Session.Load(SessionFile).Tabs.Single().Left);
        Assert.AreEqual(content, File.ReadAllText(SessionFile + ".bak"));
    }

    [TestMethod]
    public void ActiveTabOutOfRangeFallsBackToTheFirst()
    {
        Session.Save(SessionFile, new([new(Home, Home, true, false)], 7, []));
        Assert.AreEqual(0, Session.Load(SessionFile).Active);
    }

    [TestMethod]
    public async Task RestoringAMissingFolderOpensTheNearestOne()
    {
        using var pane = new Pane(new NameSearch((_, _, _, _, _) => Task.FromResult<EverythingResult?>(null)), () => true);
        await pane.RestoreAsync(Path.Combine(temp.Path, "sparita", "sotto"));

        Assert.AreEqual(temp.Path, pane.Folder);
        Assert.AreEqual("La cartella non esiste più. Ho aperto quella superiore.", pane.Notice);
    }
}

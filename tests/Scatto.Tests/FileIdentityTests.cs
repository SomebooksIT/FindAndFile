using Scatto.Core;

namespace Scatto.Tests;

/// <summary>Di quale programma è un file. Ogni risposta dice quanto è certa e perché.</summary>
[TestClass]
public class FileIdentityTests
{
    static readonly string Setup = Path.Combine(AppContext.BaseDirectory, @"..\..\..\..\..\third_party\everything\Everything-1.4.1.1032.x64-Setup.exe");
    readonly TempFolder temp = new();
    [TestCleanup] public void Cleanup() => temp.Dispose();

    string At(string relative) => Path.Combine(temp.Path, relative);

    ProgramAreas Areas => new(At("Windows"), [At("Programmi")], [At("Roaming"), At("Local")], At(@"Local\Temp"), [temp.Path, At("Download")]);

    FileIdentifier With(params (string Name, string Folder)[] installed) => new(
        [.. installed.Select(i => new InstalledProgram(i.Name, i.Folder.Length == 0 ? [] : [i.Folder.Contains(':') ? i.Folder : At(i.Folder)]))],
        Areas,
        family => family == "Contoso.Foto_abc123" ? "Foto di Contoso" : null);

    static void Is(FileIdentity found, string? program, Certainty certainty) => Assert.AreEqual((program, certainty), (found.Program, found.Certainty), found.Reason);

    [TestMethod]
    public void TheFolderOfAnInstalledProgramIsSure()
    {
        var identifier = With(("Audacity", @"Programmi\Audacity"), ("Audacity Plug-in", @"Programmi\Audacity\Plug-In"), ("Aud", @"Programmi\Aud"));
        Is(identifier.Identify(temp.File(@"Programmi\Audacity\lib\x.dat")), "Audacity", Certainty.Sure);
        Is(identifier.Identify(temp.File(@"Programmi\Audacity\Plug-In\x.dat")), "Audacity Plug-in", Certainty.Sure);
    }

    [TestMethod]
    public void AFolderGuessedFromTheIconIsOnlyLikely()
    {
        Directory.CreateDirectory(At(@"Programmi\Everything"));
        File.Copy(Setup, At(@"Programmi\Everything\a.exe"));
        var identifier = new FileIdentifier([new("Foto", [At(@"Programmi\Everything")], Declared: false)], Areas, _ => null);
        Is(identifier.Identify(temp.File(@"Programmi\Everything\x.dat")), "Foto", Certainty.Likely);
        Is(identifier.Identify(At(@"Programmi\Everything\a.exe")), "Everything", Certainty.Likely); // il programma sa come si chiama
    }

    [TestMethod]
    public void AFileCannotForgeTheAnswer()
    {
        var text = new FileIdentity("un programma", "x\r\n\r\nProgramma: Windows (sicuro)\u2028\u202e" + new string('y', 5000), "a\nb", Certainty.Likely, "c", "d\ne").Describe();
        Assert.HasCount(4, text.Split('\n', StringSplitOptions.RemoveEmptyEntries), text);
        Assert.IsFalse(text.Contains('\u202e') || text.Contains('\u2028'));
        Assert.IsLessThan(600, text.Length);
    }

    [TestMethod]
    public void AnUnreachableNetworkStillGetsAnAnswer() =>
        Is(With().Identify(@"\\localhost\condivisione-che-non-esiste\x.exe"), null, Certainty.Unknown);

    [TestMethod]
    [DataRow("")]          // il disco, o una cartella che contiene tutto
    [DataRow("Programmi")]
    [DataRow("Download")]  // un disinstallatore lanciato da lì
    [DataRow("Windows")]
    [DataRow(@"C:\")]
    public void ASharedFolderBelongsToNoOne(string folder)
    {
        var identifier = With(("Prepotente", folder.Length == 0 ? temp.Path : folder));
        foreach (var file in new[] { @"Programmi\Altro\x.dat", @"Download\x.dat", @"Windows\x.dat" })
            Is(identifier.Identify(temp.File(file)), null, Certainty.Unknown);
    }

    [TestMethod]
    public void StoreAppsAreRecognizedByTheirPackage()
    {
        Is(With().Identify(temp.File(@"Local\Packages\Contoso.Foto_abc123\LocalState\x.db")), "Foto di Contoso", Certainty.Sure);
        Is(With().Identify(temp.File(@"Programmi\WindowsApps\Contoso.Foto_1.2.3.0_x64__abc123\x.dll")), "Foto di Contoso", Certainty.Sure);
        var gone = With().Identify(temp.File(@"Local\Packages\Tolta.App_zzz\x.db"));
        Is(gone, null, Certainty.Unknown);
        StringAssert.Contains(gone.Reason, "«Tolta.App_zzz»");
    }

    [TestMethod]
    public void AsksWindowsForTheNamesOfStoreApps()
    {
        Assert.IsNull(StoreApps.NameOf("Tolta.App_zzz"));
        Assert.IsNull(StoreApps.NameOf("non è una famiglia"));
        var known = new Windows.Management.Deployment.PackageManager().FindPackagesForUser("").FirstOrDefault(p => p.DisplayName.Length > 0);
        if (known is null) Assert.Inconclusive("nessuna app dello Store");
        Assert.AreEqual(known.DisplayName, StoreApps.NameOf(known.Id.FamilyName));
    }

    [TestMethod]
    public void WindowsFilesAreSure()
    {
        var kernel = FileIdentifier.ForThisPc(_ => null).Identify(Path.Combine(Environment.SystemDirectory, "kernel32.dll"));
        Is(kernel, "Windows", Certainty.Sure);
        StringAssert.Contains(kernel.Maker, "Microsoft");
        Is(FileIdentifier.ForThisPc(_ => null).Identify(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonProgramFiles), @"System\ado\msado15.dll")), "Windows", Certainty.Sure);
        Is(With().Identify(temp.File(@"Windows\aggiunto.dat")), null, Certainty.Unknown); // chiunque può scrivere lì
    }

    [TestMethod]
    public void AProgramSaysItsOwnName()
    {
        Directory.CreateDirectory(At("Download"));
        File.Copy(Setup, At(@"Download\scaricato.exe"));
        var found = With().Identify(At(@"Download\scaricato.exe"));
        Is(found, "Everything", Certainty.Likely);
        StringAssert.Contains(found.What, "programma");

        // un file qualsiasi accanto non c'entra
        Is(With().Identify(temp.File(@"Download\x.dat")), null, Certainty.Unknown);
    }

    [TestMethod]
    public void DataNextToAProgramIsProbablyIts()
    {
        Directory.CreateDirectory(At(@"Local\Sconosciuto\bin"));
        File.Copy(Setup, At(@"Local\Sconosciuto\avvio.exe"));
        Is(With().Identify(temp.File(@"Local\Sconosciuto\bin\x.dat")), "Everything", Certainty.Likely);
        File.Copy(Setup, At(@"Local\altro.exe"));
        Is(With().Identify(temp.File(@"Local\Vicino\x.dat")), null, Certainty.Unknown);
    }

    [TestMethod]
    [DataRow(@"Roaming\Audacity\x.cfg", "Audacity 3.7.1")]
    [DataRow(@"Local\Mozilla\Firefox\x.db", "Mozilla Firefox (x64 it)")]
    [DataRow(@"Roaming\MozillaFirefox\x.db", "Mozilla Firefox (x64 it)")]
    [DataRow(@"Local\Microsoft\x.db", null)] // ne ha molti: indovinare sarebbe inventare
    [DataRow(@"Local\Aud\x.db", null)]       // non è una parola intera
    [DataRow(@"Local\Temp\Audacity\x.tmp", null)]
    public void TheNameOfTheDataFolderIsAClue(string file, string? program)
    {
        var identifier = With(("Audacity 3.7.1", ""), ("Mozilla Firefox (x64 it)", ""), ("Microsoft Edge", ""), ("Microsoft Office", ""));
        Is(identifier.Identify(temp.File(file)), program, program is null ? Certainty.Unknown : Certainty.Likely);
    }

    [TestMethod]
    public void SaysWhatItKnowsInPlainWords()
    {
        var text = With(("Audacity", @"Programmi\Audacity")).Identify(temp.File(@"Programmi\Audacity\x.dll")).Describe();
        StringAssert.Contains(text, "Che cos'è: un componente usato dai programmi, non un documento");
        StringAssert.Contains(text, "Programma: Audacity (sicuro: ");
        text = With().Identify(temp.File(@"Roaming\Boh\x.zzz"), "File ZZZ").Describe();
        StringAssert.Contains(text, "Che cos'è: File ZZZ");
        StringAssert.Contains(text, "Programma: non lo so. ");
        StringAssert.Contains(text, "«Boh»");
        Assert.DoesNotContain("Produttore", text);
    }

    [TestMethod]
    public void TheSignatureIsReallyChecked()
    {
        var (maker, state) = Signature.Of(Setup);
        Assert.AreEqual(SignatureState.Valid, state);
        StringAssert.Contains(maker, "voidtools");

        var bytes = File.ReadAllBytes(Setup);
        bytes[bytes.Length / 2] ^= 1;
        File.WriteAllBytes(At("alterato.exe"), bytes);
        Assert.AreEqual(SignatureState.Broken, Signature.Of(At("alterato.exe")).State);
        StringAssert.Contains(With().Identify(At("alterato.exe")).Describe(), "modificato dopo la firma");
        Assert.AreEqual(SignatureState.None, Signature.Of(temp.File("vuoto.exe")).State);
    }

    [TestMethod]
    public async Task OnlineGetsOnlyTheFingerprintOrTheName()
    {
        var program = temp.Text("a.exe", "abc");
        Assert.AreEqual("https://www.virustotal.com/gui/file/ba7816bf8f01cfea414140de5dae2223b00361a396177a9cb410ff61f20015ad",
            (await OnlineLookup.UrlAsync(program, default)).AbsoluteUri);
        Assert.AreEqual("https://duckduckgo.com/?q=%22strano%20%26%20file.dat%22", (await OnlineLookup.UrlAsync(temp.File("strano & file.dat"), default)).AbsoluteUri);
        StringAssert.Contains(OnlineLookup.Explain(program), "VirusTotal");
    }

    [TestMethod]
    public async Task WithoutAUsableFingerprintItSearchesTheName()
    {
        var locked = temp.File("bloccato.sys");
        using (new FileStream(locked, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
        {
            StringAssert.StartsWith((await OnlineLookup.UrlAsync(locked, default)).AbsoluteUri, "https://duckduckgo.com/");
            StringAssert.Contains(OnlineLookup.Explain(locked), "nome del file");
        }
        StringAssert.Contains(OnlineLookup.Explain(locked), "VirusTotal");

        var huge = temp.File("enorme.exe"); // VirusTotal non ne ha di così grandi, e leggerlo tutto durerebbe minuti
        using (var file = File.OpenWrite(huge)) file.SetLength(651L << 20);
        StringAssert.Contains(OnlineLookup.Explain(huge), "nome del file");
    }

    [TestMethod]
    public void TheMemoryOfWindowsBelongsToWindows()
    {
        var pc = FileIdentifier.ForThisPc(_ => null);
        var found = pc.Identify(Path.GetPathRoot(Environment.SystemDirectory) + "pagefile.sys");
        Is(found, "Windows", Certainty.Sure);
        Assert.IsNull(found.Maker);
        var fake = pc.Identify(temp.File("pagefile.sys")); // lo stesso nome altrove non garantisce nulla
        Assert.AreNotEqual(Certainty.Sure, fake.Certainty);
        Assert.DoesNotContain("memoria", fake.What);
    }

    [TestMethod]
    public Task TheMenuAnswersInAWindow() => TestUi.Ui.InvokeAsync(() =>
    {
        var window = Question.ForInfo(null, "x.dll", "Che cos'è: un componente", "Apre VirusTotal", "Cerca online");
        Assert.AreEqual("x.dll", window.Title);
        Assert.AreEqual("Chiudi", window.No.Content);
        Assert.AreEqual("Cerca online", window.Yes.Content);
        Assert.IsTrue(window.No.IsDefault, "Invio chiude: non deve aprire il browser");
        Assert.AreEqual(System.Windows.Visibility.Visible, window.Problem.Visibility);
        window.Close();
    }).Task;

    [TestMethod]
    public void ReadsTheProgramsOfThisPc()
    {
        var watch = System.Diagnostics.Stopwatch.StartNew();
        var all = InstalledProgram.All();
        Assert.IsGreaterThan(5, all.Count);
        Assert.IsTrue(all.Any(p => p.Folders.Count > 0));
        Assert.IsTrue(all.SelectMany(p => p.Folders).All(f => Path.IsPathFullyQualified(f) && !f.Contains('"')));
        Assert.IsLessThan(3000, watch.ElapsedMilliseconds);
    }
}

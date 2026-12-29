using System.Globalization;
using System.Runtime.CompilerServices;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using Scatto.Core;

namespace Scatto.Tests;

/// <summary>Fuori dall'Italia l'app è in inglese. Gli altri test valgono in italiano, qualunque sia la lingua del PC.</summary>
[TestClass, DoNotParallelize]
public partial class EnglishTests
{
#pragma warning disable CA2255
    [ModuleInitializer] internal static void OthersAreInItalian() => Lang.Italian = true;
#pragma warning restore CA2255

    [TestInitialize] public void Start() { Lang.Italian = false; CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo("en-US"); }
    [TestCleanup] public void Stop() { Lang.Italian = true; CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo("it-IT"); }

    static Entry File(long size, DateTime modified = default) => new(@"C:\a.txt", "a.txt", false, size, modified, FileAttributes.Normal);

    [TestMethod]
    public void NumbersAndDatesFollowTheUser()
    {
        var now = new DateTime(2026, 12, 29, 15, 0, 0);
        Assert.AreEqual("1 byte", File(1).SizeText);
        Assert.AreEqual("2 bytes", File(2).SizeText);
        Assert.AreEqual("1.5 KB", File(1536).SizeText);
        Assert.AreEqual("12/1/2026", File(1, new(2026, 12, 1)).DateText(now));
        Assert.AreEqual("today 2:30 PM", File(1, new(2026, 12, 29, 14, 30, 0)).DateText(now).Replace('\u202f', ' '));
        Assert.AreEqual("1,234", Lang.Number(1234));
        CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo("de-DE");
        Assert.AreEqual("01.12.2026", File(1, new(2026, 12, 1)).DateText(now), "un tedesco vede l'inglese, ma le sue date");
        CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo("ar-SA"); // il suo calendario va dal 1900 al 2077
        Assert.AreEqual("01/01/2099", File(1, new(2099, 1, 1)).DateText(now));
    }

    [TestMethod]
    public void SentencesAreWhole()
    {
        using var temp = new TempFolder();
        JobLog Log(JobKind kind, params string[] names)
        {
            var log = JobLog.Create(temp.Path, new(kind, names, @"C:\Work"));
            foreach (var name in names) log.Add(new(name, @"C:\Work\" + Path.GetFileName(name)));
            log.Finish(new(false, null));
            return log;
        }
        Assert.AreEqual("“a.txt” is now in “Work”.", Log(JobKind.Move, @"C:\a.txt").Describe());
        Assert.AreEqual("2 items copied to “Work”.", Log(JobKind.Copy, @"C:\a.txt", @"C:\b.txt").Describe());
        Assert.AreEqual("Drop to move the item to “Work”. Hold Ctrl to copy.", DropRules.Describe(JobKind.Move, 1, @"C:\Work"));
        Assert.AreEqual("This folder already contains “a”.", FileNames.Check("a", ["a"], null).Error);
    }

    /// <summary>Tutto ciò che si legge nella finestra, compresi suggerimenti, menu, guida e ciò che dice un lettore di schermo.</summary>
    [TestMethod]
    public Task NothingInTheWindowIsInItalian() => TestUi.Ui.InvokeAsync(async () =>
    {
        CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo("en-US");
        using var folder = new TempFolder();
        folder.Text("a.txt", "alfa");
        var session = folder.Path + @"\s\session.json";
        Session.Save(session, new([new(folder.Path, folder.Folder("other"), true, false)], 0, [folder.Path], false));
        var window = new MainWindow(session, new(folder.Path + @"\s\logs", "x.exe")) { WindowStartupLocation = WindowStartupLocation.Manual, Left = -5000, Top = -5000, ShowActivated = false, ShowInTaskbar = false };
        window.Show();
        try
        {
            var pane = (Pane)window.LeftView.DataContext;
            for (var i = 0; i < 300 && pane.Items.Count == 0; i++) await Task.Delay(10);
            var seen = new HashSet<string>();
            void Look() { window.UpdateLayout(); Collect(window, seen); foreach (var item in ((ContextMenu)window.Resources["ListMenu"]).Items) Collect(item, seen); }
            Look();
            pane.ToggleCleanup();
            pane.ShowGroup(CleanupGroup.Copies, onlyOld: true);
            Look();
            pane.ToggleCleanup();
            pane.SelectedPaths = [folder.Path + @"\a.txt"];
            window.PreviewButton.RaiseEvent(new(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));
            await Task.Delay(300);
            Look();
            await pane.SearchAsync("niente", false);
            Look();
            foreach (var title in new[] { T("Rinomina il file", "Rename the file"), T("Nuova cartella", "New folder") }) Collect(Question.ForName(null, title, "a.txt", _ => new(null)), seen);
            Collect(Question.ForConfirm(null, "Title", "Text", "Yes"), seen);
            // la descrizione l'ha scritta chi ha fatto il file, nella sua lingua
            foreach (var path in new[] { folder.Path + @"\a.exe", Path.Combine(Environment.SystemDirectory, "kernel32.dll"), Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData) + @"\Contoso\x.dat" })
                Collect(Question.ForInfo(null, "Title", FileIdentifier.ForThisPc(_ => null).Identify(path) is var id ? (id with { Description = null }).Describe() : "", OnlineLookup.Explain(path), "Search online"), seen);
            var disks = new DisksWindow(_ => { }, (_, _) => Task.FromResult<IReadOnlyDictionary<string, long>>(new Dictionary<string, long>()));
            await disks.RefreshAsync();
            Collect(disks, seen);
            foreach (var row in new[] { new DiskRow(new(@"C:\", "", "")), new(new(@"D:\", "", "")) })
            {
                seen.Add(row.Spoken);
                row.Show(row.Path[0] == 'C' ? new DiskSpace(100, 5) : null);
                foreach (var status in new[] { 0, 1, 2 }) { row.Show(new DiskHealth("Disk", 3, status)); seen.Add(row.Spoken); }
            }
            foreach (var bar in Disks.Heaviest(@"C:\", new Dictionary<string, long> { ["a"] = 1 }, 2, 1).Concat(Disks.Heaviest(@"C:\", new Dictionary<string, long> { ["a"] = 1 }, 2, 2))) seen.Add(bar.Name);
            disks.Close();
            window.StartUpdates(new(new System.Net.Http.HttpClient(new FakeGitHub()), new(1, 1, 0), folder.Path + @"\s\update"));
            await window.CheckUpdatesAsync(asked: true);
            Assert.AreEqual("FindAndFile 1.2.0 is available.", window.UpdateText.Text);
            Look();

            Assert.IsGreaterThan(80, seen.Count, "il giro deve aver letto davvero la finestra");
            var italian = seen.Where(t => Italiano().IsMatch(t)).ToArray();
            Assert.IsEmpty(italian, string.Join(" | ", italian));
        }
        finally
        {
            window.StopSearches();
            window.Close();
        }
    }).Task.Unwrap();

    [GeneratedRegex(@"[àèéìòù«]|\b(il|la|le|gli|di|della|nel|nella|per|con|che|non|una?|nome|cartell[ae]|cerca|copia|copie|sposta|elimina|annulla|apri|chiudi|nuov[ao]|tutt[io]|altro|elementi|elemento|pannell[oi]|scheda|dischi|preferiti|anteprima|invio|canc|crea|tipo)\b", RegexOptions.IgnoreCase)]
    private static partial Regex Italiano();

    /// <remarks>Le voci con un comando sono quelle di WPF per il testo: seguono già la lingua di Windows.</remarks>
    static void Collect(object? thing, HashSet<string> seen)
    {
        void Add(object? value) { if (value is string { Length: > 1 } text && !text.Contains(@"\")) seen.Add(text); }
        if (thing is not DependencyObject element) return;
        Add(System.Windows.Automation.AutomationProperties.GetName(element));
        if (thing is FrameworkElement f) Add(f.ToolTip);
        switch (thing)
        {
            case Window w: Add(w.Title); break;
            case TextBlock { Inlines.Count: > 0 } t: Add(new TextRange(t.ContentStart, t.ContentEnd).Text); break;
            case MenuItem { Command: null } m: Add(m.Header); Add(m.InputGestureText); break;
            case HeaderedContentControl h: Add(h.Header); break;
        }
        if (thing is ContentControl c) Add(c.Content);
        if (thing is ListView { View: GridView view }) foreach (var column in view.Columns) Add(column.Header);
        if (thing is FrameworkElement and { ContextMenu: { } menu }) Collect(menu, seen);
        foreach (var child in LogicalTreeHelper.GetChildren(element)) Collect(child, seen);
    }
}

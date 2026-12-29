using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using Scatto.Core;
using static Scatto.Tests.TestUi;

namespace Scatto.Tests;

/// <summary>La finestra vera, fuori dallo schermo, con i motori veri e una sessione temporanea.</summary>
[TestClass, DoNotParallelize]
public partial class MainWindowTests
{
    /// <summary>Con quello vecchio di Windows, in tema scuro il testo chiaro finisce su uno sfondo bianco.</summary>
    [TestMethod]
    public Task TheListHasTheStyleOfWindows11() => WithWindow(async (window, folder, pane) =>
    {
        Assert.AreSame(window.FindResource(typeof(ListView)), window.LeftView.List.Style);
        await TestUi.Settle();
    });

    static Task WithWindow(Func<MainWindow, TempFolder, Pane, Task> test) => WithWindow(test, null);

    static async Task WithWindow(Func<MainWindow, TempFolder, Pane, Task> test, Dialogs? dialogs, bool guideSeen = true)
    {
        using var folder = new TempFolder();
        folder.Text("a.txt", "alfa");
        folder.Text("b.txt", "alfa beta");
        folder.Folder("altra");
        var session = Path.Combine(folder.Path, "sotto", "session.json");
        Session.Save(session, new([new(folder.Path, Path.Combine(folder.Path, "altra"), true, false)], 0, [], guideSeen));
        await Ui.InvokeAsync(async () =>
        {
            var logs = Path.Combine(folder.Path, "sotto", "registri");
            var runner = new JobRunner(logs, Path.Combine(AppContext.BaseDirectory, "FindAndFile.exe"));
            var window = new MainWindow(session, runner, dialogs) { WindowStartupLocation = WindowStartupLocation.Manual, Left = -5000, Top = -5000, ShowActivated = false, ShowInTaskbar = false };
            window.Show();
            try
            {
                var pane = (Pane)window.LeftView.DataContext;
                await Until(() => pane.Folder.Length > 0 && !pane.IsBusy);
                await test(window, folder, pane);
            }
            finally
            {
                await runner.IdleAsync();
                await Settle();
                window.StopSearches();
                window.Close();
                if (Directory.Exists(logs)) // annullare una copia la mette nel cestino vero
                    OperationsTestBase.DeleteFromBin([.. Directory.GetFiles(logs).SelectMany(f => JobLog.Load(f)!.Done).Select(s => s.Result).OfType<string>().Where(OperationsTestBase.InBin)]);
            }
        }).Task.Unwrap();
    }

    static async Task Until(Func<bool> condition)
    {
        var watch = Stopwatch.StartNew();
        while (!condition())
        {
            Assert.IsLessThan(10_000, watch.ElapsedMilliseconds, "attesa troppo lunga");
            await Task.Delay(10);
        }
        await Settle();
    }

    static void Press(UIElement target, Key key) => target.RaiseEvent(
        new KeyEventArgs(Keyboard.PrimaryDevice, PresentationSource.FromVisual(target), 0, key) { RoutedEvent = Keyboard.PreviewKeyDownEvent });

    static bool ListHasFocus(MainWindow window) => FocusManager.GetFocusedElement(window) is ListViewItem;

    static async Task Search(MainWindow window, Pane pane, string text)
    {
        window.ContentMode.IsChecked = true;
        window.SearchBox.Text = text;
        Press(window.SearchBox, Key.Enter);
        await Until(() => pane.IsSearching && !pane.IsBusy);
    }

    [TestMethod]
    public Task EachModeRemembersItsScope() => WithWindow(async (window, _, _) =>
    {
        Assert.IsTrue(window.NamesMode.IsChecked);
        Assert.AreEqual(0, window.Scope.SelectedIndex);
        Press(window.SearchBox, Key.Tab);
        Assert.IsTrue(window.ContentMode.IsChecked);
        Assert.AreEqual(1, window.Scope.SelectedIndex);
        Assert.AreEqual("Cerca nel contenuto (Invio per cercare)", window.SearchHint.Text);

        window.Scope.SelectedIndex = 0;
        Press(window.SearchBox, Key.Tab);
        Assert.IsTrue(window.NamesMode.IsChecked);
        window.Scope.SelectedIndex = 1;
        Press(window.SearchBox, Key.Tab);
        Assert.AreEqual(0, window.Scope.SelectedIndex);
        await Settle();
    });

    [TestMethod]
    public Task ContentWaitsForEnter() => WithWindow(async (window, _, pane) =>
    {
        window.ContentMode.IsChecked = true;
        window.SearchBox.Text = "alfa";
        await Settle();
        Assert.IsNull(pane.Search);
        Assert.AreEqual(Visibility.Visible, window.SendButton.Visibility);

        Press(window.SearchBox, Key.Enter);
        await Until(() => pane.IsSearching && !pane.IsBusy);
        Assert.HasCount(2, pane.Items);
        Assert.AreEqual(Visibility.Collapsed, window.SendButton.Visibility);
        Assert.IsFalse(ListHasFocus(window));

        window.SearchBox.Text = "beta";
        Assert.HasCount(2, pane.Items);
        Press(window.SearchBox, Key.Enter); // testo nuovo: cerca, non apre i risultati vecchi
        await Until(() => pane.SearchText == "beta" && !pane.IsBusy);
        Assert.AreEqual("b.txt", pane.Items.Single().Name);
        Assert.IsFalse(ListHasFocus(window));

        Press(window.SearchBox, Key.Enter);
        await Settle();
        Assert.IsTrue(ListHasFocus(window));
    });

    [TestMethod]
    public Task ChangingScopeRepeatsOnlyASearchAlreadySent() => WithWindow(async (window, _, pane) =>
    {
        window.ContentMode.IsChecked = true;
        window.SearchBox.Text = "alfa";
        window.Scope.SelectedIndex = 0;
        await Settle();
        Assert.IsNull(pane.Search);
        window.Scope.SelectedIndex = 1;
        Press(window.SearchBox, Key.Enter);
        await Until(() => pane.IsSearching && !pane.IsBusy);
        window.Scope.SelectedIndex = 0;
        await Until(() => !pane.IsBusy);
        Assert.IsTrue(pane.Search!.Everywhere);
    });

    [TestMethod]
    public Task GoingToNamesSearchesAtOnce() => WithWindow(async (window, _, pane) =>
    {
        window.ContentMode.IsChecked = true;
        window.SearchBox.Text = "alfa";
        window.NamesMode.IsChecked = true;
        await Settle();
        Assert.AreEqual(new ActiveSearch("alfa", true), pane.Search);
        Assert.AreEqual(Visibility.Collapsed, window.SendButton.Visibility);
    });

    [TestMethod]
    public Task TheBoxFollowsThePaneButKeepsUnsentText() => WithWindow(async (window, _, left) =>
    {
        await Search(window, left, "alfa");
        window.Activate(right: true);
        Assert.AreEqual("", window.SearchBox.Text);
        window.NamesMode.IsChecked = true;

        window.Activate(right: false);
        Assert.AreEqual("alfa", window.SearchBox.Text);
        Assert.IsTrue(window.ContentMode.IsChecked);
        Assert.AreEqual(1, window.Scope.SelectedIndex);

        window.SearchBox.Text = "da cercare";
        window.Activate(right: true);
        Assert.AreEqual("da cercare", window.SearchBox.Text);
        Assert.AreEqual(Visibility.Visible, window.SendButton.Visibility);
    });

    [TestMethod]
    public Task EscapeClearsUnsentText() => WithWindow(async (window, _, pane) =>
    {
        window.ContentMode.IsChecked = true;
        window.SearchBox.Text = "alfa";
        Press(window.SearchBox, Key.Escape);
        await Settle();
        Assert.AreEqual("", window.SearchBox.Text);
        Assert.AreEqual(Visibility.Collapsed, window.SendButton.Visibility);

        await Search(window, pane, "alfa");
        Press(window.SearchBox, Key.Escape);
        await Until(() => !pane.IsSearching && !pane.IsBusy);
        Assert.AreEqual("", window.SearchBox.Text);
        Assert.IsNull(pane.Coverage);
    });

    [TestMethod]
    public Task ClearingTheBoxGoesBackToTheFolder() => WithWindow(async (window, _, pane) =>
    {
        await Search(window, pane, "alfa");
        window.SearchBox.Text = "";
        await Until(() => !pane.IsSearching && !pane.IsBusy);
        Assert.IsNull(pane.Search);
    });

    [TestMethod]
    public Task LeavingTheAppEndsTheScan() => WithWindow(async (window, _, pane) =>
    {
        await pane.OpenAsync(@"C:\Windows");
        window.ContentMode.IsChecked = true;
        window.SearchBox.Text = "\"zq xj kv\"";
        Press(window.SearchBox, Key.Enter);
        await Until(() => Running() == 1);
        window.StopSearches();
        await Until(() => Running() == 0);

        static int Running() => Process.GetProcessesByName("rg").Count(p => { try { return p.MainModule?.FileName == Ripgrep.Executable; } catch { return false; } });
    });

    static void Choose(MainWindow window, bool right)
    {
        var button = right ? window.RightChoice : window.LeftChoice;
        button.IsChecked = true;
        button.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));
    }

    [TestMethod]
    public Task TheChosenPaneIsTheOneSearched() => WithWindow(async (window, folder, left) =>
    {
        var right = (Pane)window.RightView.DataContext;
        await Until(() => right.Folder.Length > 0 && !right.IsBusy);
        Assert.IsTrue(window.LeftChoice.IsChecked);

        await Search(window, left, "alfa");
        Choose(window, right: true);
        Assert.AreEqual("alfa", window.SearchBox.Text);
        Assert.AreEqual(Visibility.Visible, window.SendButton.Visibility);
        Press(window.SearchBox, Key.Enter);
        await Until(() => right.IsSearching && !right.IsBusy);
        Assert.IsEmpty(right.Items); // la cartella "altra" è vuota
        Assert.HasCount(2, left.Items);

        window.SearchBox.Text = "beta";
        window.SendButton.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));
        await Until(() => right.SearchText == "beta" && !right.IsBusy);

        Choose(window, right: false); // il pannello ha già una sua ricerca: si ritrova quella
        await Settle();
        Assert.AreEqual("alfa", window.SearchBox.Text);
        Assert.HasCount(2, left.Items);
    });

    [TestMethod]
    public Task ChoosingAPaneRepeatsANameSearchThere() => WithWindow(async (window, _, left) =>
    {
        window.SearchBox.Text = "a.txt";
        await Settle();
        Choose(window, right: true);
        await Settle();
        Assert.AreEqual("a.txt", ((Pane)window.RightView.DataContext).SearchText);
        Assert.AreEqual("a.txt", left.SearchText);
    });

    [TestMethod]
    public Task ClickingAnywhereInAPaneChoosesIt() => WithWindow(async (window, _, _) =>
    {
        void Click(PaneView view) => view.RaiseEvent(new MouseButtonEventArgs(Mouse.PrimaryDevice, 0, MouseButton.Left) { RoutedEvent = Mouse.PreviewMouseDownEvent });
        Click(window.RightView);
        Assert.IsTrue(window.RightChoice.IsChecked);
        Click(window.LeftView);
        Assert.IsTrue(window.LeftChoice.IsChecked);
        await Settle();
        // Anche lo sfondo deve ricevere il clic, non solo testi e pulsanti.
        Assert.IsNotNull(window.RightView.InputHitTest(new Point(window.RightView.ActualWidth / 2, window.RightView.ActualHeight - 60)));
    });

    [TestMethod]
    public Task WithOnePaneThereIsNothingToChoose() => WithWindow(async (window, _, _) =>
    {
        Assert.AreEqual(Visibility.Visible, window.PaneChoice.Visibility);
        Choose(window, right: true);
        window.ToggleRight();
        await Settle();
        Assert.AreEqual(Visibility.Collapsed, window.PaneChoice.Visibility);
        Assert.IsTrue(window.LeftChoice.IsChecked);
        window.ToggleRight();
        Assert.AreEqual(Visibility.Visible, window.PaneChoice.Visibility);
    });
}

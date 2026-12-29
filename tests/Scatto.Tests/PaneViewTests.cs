using System.Reflection;
using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;
using Scatto.Core;

using static Scatto.Tests.TestUi;

namespace Scatto.Tests;

/// <summary>Il pannello vero, in una finestra fuori dallo schermo che non prende il fuoco.</summary>
[TestClass, DoNotParallelize]
public class PaneViewTests
{
    static Entry Item(int i, string prefix = "") => new($@"C:\finto\{prefix}{i:000000}.txt", $"{prefix}{i:000000}.txt", false, i, default, FileAttributes.Normal);
    static Entry[] Items(int count, string prefix = "") => [.. Enumerable.Range(0, count).Select(i => Item(i, prefix))];

    /// <summary>Cartella finta di cui il test decide il contenuto; la ricerca "ab" dà 5.000 risultati in due passaggi.</summary>
    static Task WithView(Func<Pane, PaneView, ScrollViewer, Action<Entry[]>, Task> test, ContentSearch? search = null) => Ui.InvokeAsync(async () =>
    {
        Entry[] content = Items(5000);
        var names = new NameSearch((text, max, _, _, _) => Task.FromResult<EverythingResult?>(new(5000, Items(Math.Min(max, 5000), text))));
        using var pane = new Pane(names, () => true, (_, _, _) => Task.FromResult<IReadOnlyList<Entry>>(content), search);
        var view = new PaneView { DataContext = pane };
        var window = new Window { Content = view, Width = 700, Height = 400, Left = -5000, Top = -5000, ShowActivated = false, ShowInTaskbar = false };
        window.Show();
        try
        {
            await pane.OpenAsync(@"C:\finto");
            await Settle();
            await test(pane, view, Find<ScrollViewer>(view.List), items => content = items);
        }
        finally { window.Close(); }
    }).Task.Unwrap();

    static T Find<T>(DependencyObject root) where T : DependencyObject
    {
        for (var i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++)
        {
            var child = VisualTreeHelper.GetChild(root, i);
            if (child is T match) return match;
            if (Find<T>(child) is { } nested) return nested;
        }
        return null!;
    }

    [TestMethod]
    public Task RefreshKeepsScrollAndSelection() => WithView(async (pane, view, scroll, setContent) =>
    {
        view.List.SelectedIndex = 3;
        scroll.ScrollToVerticalOffset(1000);
        await Settle();
        setContent([.. Items(5000), Item(9999)]);
        await pane.RefreshAsync();
        await Settle();

        Assert.HasCount(5001, pane.Items);
        Assert.AreEqual(1000, scroll.VerticalOffset, 1);
        Assert.AreEqual(Item(3), view.List.SelectedItem);
    });

    /// <summary>Quando arriva il peso, o cambia un file, l'elemento non è più uguale a prima ma per l'utente è lo stesso.</summary>
    [TestMethod]
    [DataRow(true, DisplayName = "scelti con Ctrl")]
    [DataRow(false, DisplayName = "un solo clic, poi Maiusc gestito da WPF")]
    public Task ShiftStartsFromTheSameItemEvenIfItsSizeChanged(bool several) => WithView(async (pane, view, _, setContent) =>
    {
        view.List.Choose(Item(1));
        if (several) foreach (var i in new[] { 6, 1, 1 }) view.List.Toggle(Item(i));
        setContent([.. Items(5000).Select(e => e with { Size = e.Size + 1000 })]);
        await pane.RefreshAsync();
        await Settle();

        var clicked = pane.Items[4];
        if (several) view.List.SelectTo(clicked);
        else typeof(ListBox).GetMethod("MakeAnchorSelection", BindingFlags.Instance | BindingFlags.NonPublic)!
            .Invoke(view.List, [view.List.ItemContainerGenerator.ContainerFromItem(clicked), true]);
        CollectionAssert.AreEqual(pane.Items.Skip(1).Take(4).Select(e => e.Path).ToArray(), pane.SelectedPaths.Order().ToArray());
    });

    [TestMethod]
    public Task AnotherFolderStartsFromTheTop() => WithView(async (pane, view, scroll, _) =>
    {
        scroll.ScrollToVerticalOffset(1000);
        await Settle();
        await pane.OpenAsync(@"C:\altra");
        await Settle();
        Assert.AreEqual(0, scroll.VerticalOffset);
    });

    [TestMethod]
    public Task NewSearchTextStartsFromTheTop() => WithView(async (pane, view, scroll, _) =>
    {
        await pane.SearchAsync("a", true);
        scroll.ScrollToVerticalOffset(1000);
        await Settle();
        await pane.SearchAsync("ab", true);
        await Settle();
        Assert.AreEqual(0, scroll.VerticalOffset);
    });

    [TestMethod]
    public Task FullListKeepsTheScrollOfTheFirstResults() => WithView(async (pane, view, scroll, _) =>
    {
        var searching = pane.SearchAsync("ab", true);
        await Task.Delay(50); // sono arrivati i primi 200, non ancora i 5.000
        Assert.HasCount(200, pane.Items);
        await Settle();
        scroll.ScrollToVerticalOffset(100);
        await Settle();
        await searching;
        await Settle();
        Assert.HasCount(5000, pane.Items);
        Assert.AreEqual(100, scroll.VerticalOffset, 1);
    });

    [TestMethod]
    public Task SelectionTooLargeToRestoreIsClearedEverywhere() => WithView(async (pane, view, _, setContent) =>
    {
        setContent(Items(8000));
        await pane.RefreshAsync();
        pane.SelectedPaths = [.. Items(6000).Select(e => e.Path)];
        await Settle();
        Assert.IsEmpty(view.List.SelectedItems);
        Assert.IsEmpty(pane.SelectedPaths); // mai una selezione che l'utente non vede
    });

    [TestMethod]
    [DataRow(3000)]
    [DataRow(5000)]
    public Task LargeSelectionSurvivesARefreshQuickly(int selected) => WithView(async (pane, view, scroll, setContent) =>
    {
        pane.SelectedPaths = [.. Items(selected).Select(e => e.Path)];
        await Settle();
        setContent([.. Items(5000), .. selected == 5000 ? [] : new[] { Item(9999) }]);
        var watch = Stopwatch.StartNew();
        await pane.SortByAsync(SortColumn.Size);
        await pane.RefreshAsync();
        await Settle();

        Assert.HasCount(selected, view.List.SelectedItems);
        Assert.IsLessThan(2000, watch.ElapsedMilliseconds); // circa 1 s, costo noto di WPF: qui si escludono i blocchi di più secondi
    });

    [TestMethod]
    public async Task ContentSearchSaysWhatItCoversAndOffersMore()
    {
        using var folder = new TempFolder();
        string[] files = [folder.File("a.txt"), folder.File("b.txt")];
        var hold = new TaskCompletionSource();
        var scans = new List<bool>();
        var search = new ContentSearch((_, _, _) => Task.FromResult(new IndexResult([], IndexStatus.Ok)), async (request, found, ct) =>
        {
            scans.Add(request.IncludeAll);
            if (scans.Count == 1) await hold.Task;
            foreach (var file in files) found(file);
            await Task.Delay(400, ct);
            return ScanOutcome.Complete;
        }, _ => []);

        await WithView(async (pane, view, _, _) =>
        {
            Assert.AreEqual(Visibility.Collapsed, view.CoverageBar.Visibility);
            await pane.OpenAsync(folder.Path);
            var searching = pane.SearchContentAsync("alfa", everywhere: false);
            while (!pane.IsSearching) await Task.Delay(10);
            Assert.AreEqual("Cerco nel contenuto…", view.CountText.Text);
            Assert.AreEqual(Visibility.Collapsed, view.IncludeAllButton.Visibility);

            hold.SetResult();
            while (pane.Items.Count == 0) await Task.Delay(10);
            Assert.AreEqual("2 risultati, cerco ancora…", view.CountText.Text);
            await searching;
            Assert.AreEqual("2 risultati", view.CountText.Text);
            Assert.AreEqual(Visibility.Visible, view.CoverageBar.Visibility);
            Assert.AreEqual(pane.Coverage, view.CoverageText.Text);
            Assert.AreEqual(Visibility.Visible, view.IncludeAllButton.Visibility);

            view.IncludeAllButton.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));
            while (pane.IsBusy) await Task.Delay(10);
            CollectionAssert.AreEqual(new[] { false, true }, scans);
            Assert.AreEqual(Visibility.Collapsed, view.IncludeAllButton.Visibility);

            await pane.EndSearchAsync();
            Assert.AreEqual(Visibility.Collapsed, view.CoverageBar.Visibility);
        }, search);
    }
}

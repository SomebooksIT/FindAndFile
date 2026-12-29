using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using Scatto.Core;

namespace Scatto.Tests;

/// <summary>La finestra "Dischi", con dischi inventati.</summary>
[TestClass, DoNotParallelize]
public class DisksWindowTests
{
    const long GB = 1L << 30;
    static readonly Place C = new(@"C:\", "Disco locale (C:)", ""), D = new(@"D:\", "Foto (D:)", ""), Z = new(@"Z:\", "Rete (Z:)", "");

    static Task<IReadOnlyDictionary<string, long>> Weigh(string root, CancellationToken ct) => Task.FromResult<IReadOnlyDictionary<string, long>>(
        root == C.Path ? new Dictionary<string, long> { ["Users"] = 200 * GB, ["Windows"] = 50 * GB } : root == D.Path ? new Dictionary<string, long> { ["Vacanze"] = 5 * GB } : new Dictionary<string, long>());

    static DiskSpace? Space(string root) => root == C.Path ? new(476 * GB, 171 * GB) : root == D.Path ? new(100 * GB, 3 * GB) : null;

    static Task Run(Func<DisksWindow, Task> test, WeighFolders? weigh = null, Func<string, DiskSpace?>? space = null, Action<string>? open = null, Func<Task<Place[]>>? drives = null) => TestUi.Ui.InvokeAsync(async () =>
    {
        var window = new DisksWindow(open ?? (_ => { }), weigh ?? Weigh)
        {
            Drives = drives ?? (() => Task.FromResult(new[] { D, C, Z })), Space = space ?? Space, LooseFiles = _ => 0,
            Health = () => new Dictionary<char, DiskHealth> { ['C'] = new("Lexar", 4, 0), ['D'] = new("Vecchio", 3, 2) },
            SystemRoot = C.Path, WindowStartupLocation = WindowStartupLocation.Manual, Left = -5000, Top = -5000, ShowActivated = false, ShowInTaskbar = false,
        };
        window.Show();
        try { await test(window); }
        finally { window.Close(); }
    }).Task.Unwrap();

    static async Task Until(Func<bool> condition)
    {
        for (var i = 0; !condition(); i++) { Assert.IsLessThan(500, i, "attesa troppo lunga"); await Task.Delay(10); }
        await TestUi.Settle();
    }

    static DiskRow Row(DisksWindow window, Place place) => window.DiskList.Items.Cast<DiskRow>().Single(r => r.Path == place.Path);
    static string[] Names(DisksWindow window) => [.. window.Folders.Items.Cast<FolderBar>().Select(b => b.Name)];

    [TestMethod]
    public Task ShowsEveryDiskAndWhatFillsTheOneWithWindows() => Run(async window =>
    {
        await Until(() => window.Folders.Items.Count > 0 && Row(window, D).HealthText.Length > 0);

        Assert.AreEqual("305 GB occupati · 171 GB liberi · 476 GB in tutto", Row(window, C).SpaceText);
        Assert.IsFalse(Row(window, C).AlmostFull);
        Assert.IsTrue(Row(window, D).AlmostFull);
        Assert.IsFalse(Row(window, C).IsAtRisk);
        Assert.IsTrue(Row(window, D).IsAtRisk);
        Assert.IsFalse(Row(window, Z).HasSpace);
        StringAssert.Contains(Row(window, Z).SpaceText, "Non risponde");
        CollectionAssert.AreEqual(new[] { "Users", "Windows" }, Names(window));
        StringAssert.Contains(window.FoldersTitle.Text, "(C:)");
    });

    [TestMethod]
    public Task ChoosingAnotherDiskShowsItsFolders() => Run(async window =>
    {
        await Until(() => window.Folders.Items.Count > 0);
        window.DiskList.SelectedItem = Row(window, D);
        await Until(() => Names(window) is ["Vacanze"]);
        window.DiskList.SelectedItem = Row(window, Z);
        await Until(() => window.FoldersNote.Text.Contains("Everything"));
        Assert.IsEmpty(Names(window), "le cartelle dell'altro disco non devono restare");
    });

    /// <summary>I pesi del disco lasciato arrivano tardi: non devono coprire quelli del disco scelto dopo.</summary>
    [TestMethod]
    public async Task ALateAnswerDoesNotReplaceTheChosenDisk()
    {
        var late = new TaskCompletionSource<IReadOnlyDictionary<string, long>>();
        await Run(async window =>
        {
            await Until(() => window.DiskList.SelectedItem is DiskRow { Path: @"C:\" });
            Assert.AreEqual(Visibility.Visible, window.Weighing.Visibility);
            window.DiskList.SelectedItem = Row(window, D);
            await Until(() => Names(window) is ["Vacanze"]);
            late.SetResult(new Dictionary<string, long> { ["Users"] = 1 });
            await Task.Delay(50);
            await TestUi.Settle();
            CollectionAssert.AreEqual(new[] { "Vacanze" }, Names(window));
            Assert.AreEqual(Visibility.Collapsed, window.Weighing.Visibility);
        }, (root, ct) => root == C.Path ? late.Task : Weigh(root, ct));
    }

    [TestMethod]
    public async Task ASlowDiskDoesNotHoldUpTheOthers()
    {
        using var answer = new ManualResetEventSlim();
        await Run(async window =>
        {
            await Until(() => window.DiskList.Items.Count == 3 && Row(window, C).HasSpace && window.Folders.Items.Count > 0);
            StringAssert.Contains(Row(window, Z).SpaceText, "Leggo");
            answer.Set();
            await Until(() => Row(window, Z).SpaceText.Contains("Non risponde"));
        }, space: root => { if (root == Z.Path) answer.Wait(); return Space(root); });
    }

    [TestMethod]
    public async Task AClickOnAFolderOpensIt()
    {
        string? opened = null;
        await Run(async window =>
        {
            await Until(() => window.Folders.Items.Count > 0);
            var row = (ContentPresenter)window.Folders.ItemContainerGenerator.ContainerFromIndex(0);
            ((Button)System.Windows.Media.VisualTreeHelper.GetChild(row, 0)).RaiseEvent(new(ButtonBase.ClickEvent));
            Assert.AreEqual(@"C:\Users", opened);
        }, open: path => opened = path);
    }

    [TestMethod]
    public async Task RefreshingKeepsTheChosenDiskAndForgetsTheRemovedOnes()
    {
        Place[] places = [C, D, Z];
        await Run(async window =>
        {
            await Until(() => window.Folders.Items.Count > 0);
            window.DiskList.SelectedItem = Row(window, D);
            places = [C, D];
            await window.RefreshAsync();
            Assert.HasCount(2, window.DiskList.Items);
            Assert.AreEqual(D.Path, ((DiskRow)window.DiskList.SelectedItem).Path);
            places = [C];
            await window.RefreshAsync();
            Assert.AreEqual(C.Path, ((DiskRow)window.DiskList.SelectedItem).Path);
        }, drives: () => Task.FromResult(places));
    }
}

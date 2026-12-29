using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Threading;
using Scatto.Core;

namespace Scatto.Tests;

/// <summary>La parte guidata della finestra: barra dei comandi, riga di aiuto, guida e domande.</summary>
public partial class MainWindowTests
{
    static void Click(Button button) => button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
    static Dialogs Answer(string? name = null, bool yes = false, string? folder = null) => new((_, _, _) => name, (_, _, _) => yes, (_, _) => folder);
    static bool Exists(TempFolder folder, string name) => Path.Exists(Path.Combine(folder.Path, name));

    [TestMethod]
    public Task ButtonsFollowTheSelection() => WithWindow(async (window, folder, pane) =>
    {
        Assert.IsFalse(window.CopyButton.IsEnabled || window.RenameButton.IsEnabled || window.UndoButton.IsEnabled);
        Assert.IsTrue(window.NewFolderButton.IsEnabled);
        StringAssert.StartsWith(window.Status.Text, "Seleziona un file");

        pane.SelectedPaths = [Path.Combine(folder.Path, "a.txt")];
        Assert.IsTrue(window.CopyButton.IsEnabled && window.RenameButton.IsEnabled && window.DeleteButton.IsEnabled);
        Assert.AreEqual("Copia a destra", window.CopyButton.Content);
        StringAssert.Contains(window.Status.Text, "«altra»");

        window.ToggleRight();
        Assert.AreEqual("Copia in…", window.CopyButton.Content);
        Assert.AreEqual("Due pannelli", window.PanesButton.Content);
        window.ToggleRight();
        window.Activate(right: true);
        Assert.IsFalse(window.CopyButton.IsEnabled, "la selezione è nell'altro pannello");
        Assert.AreEqual("Copia a sinistra", window.CopyButton.Content);
        await TestUi.Settle();
    });

    [TestMethod]
    public Task KeepsTheEndOfALongPathVisible() => WithWindow(async (window, folder, pane) =>
    {
        window.Width = 700;
        await TestUi.Settle();
        var box = window.LeftView.PathBox;
        Assert.IsGreaterThan(box.ViewportWidth, box.ExtentWidth, "il percorso deve essere più lungo della casella");
        Assert.AreEqual(box.ExtentWidth - box.ViewportWidth, box.HorizontalOffset, 1);
    });

    [TestMethod]
    public Task CopiesToTheOtherPaneAndUndoes() => WithWindow(async (window, folder, pane) =>
    {
        var right = (Pane)window.RightView.DataContext;
        pane.SelectedPaths = [Path.Combine(folder.Path, "a.txt")];
        Click(window.CopyButton);
        await Until(() => right.Items.Count == 1);
        Assert.HasCount(1, right.SelectedPaths);
        Assert.IsTrue(Exists(folder, "a.txt"));
        await Until(() => window.Status.Text.Contains("Annulla"));
        Assert.AreEqual("Annulla copia", window.UndoButton.Content);
        Assert.IsTrue(window.UndoButton.IsEnabled);
        var copy = right.Items[0].Path;
        Click(window.UndoButton);
        await Until(() => right.Items.Count == 0 && !window.UndoButton.IsEnabled);
        Assert.IsFalse(File.Exists(copy));
        await Until(() => window.RightView.EmptyText.Text.Contains("vuota"));
    });

    [TestMethod]
    public Task MovesWithF6() => WithWindow(async (window, folder, pane) =>
    {
        pane.SelectedPaths = [Path.Combine(folder.Path, "a.txt"), Path.Combine(folder.Path, "b.txt")];
        Press(window.LeftView.List, Key.F6);
        await Until(() => Exists(folder, @"altra\a.txt") && Exists(folder, @"altra\b.txt") && pane.Items.All(i => i.IsFolder));
        Assert.IsFalse(Exists(folder, "a.txt"));
        Assert.AreEqual("Annulla spostamento", window.UndoButton.Content);
    });

    [TestMethod]
    public Task CreatesAndRenames()
    {
        var names = new Queue<string>(["Fatture", "nota.txt", "lettera.txt"]);
        return WithWindow(async (window, folder, pane) =>
        {
            Press(window.LeftView.List, Key.F7);
            await Until(() => pane.SelectedPaths is [var path] && path.EndsWith("Fatture"));
            Assert.IsTrue(Directory.Exists(Path.Combine(folder.Path, "Fatture")));
            Click(window.NewFileButton);
            await Until(() => pane.SelectedPaths is [var path] && path.EndsWith("nota.txt"));
            Press(window.LeftView.List, Key.F2);
            await Until(() => pane.SelectedPaths is [var path] && path.EndsWith("lettera.txt"));
            Assert.IsFalse(Exists(folder, "nota.txt"));
        }, new((_, _, _) => names.Dequeue(), (_, _, _) => false, (_, _) => null));
    }

    [TestMethod]
    public Task WithOnePaneAsksWhere()
    {
        var target = "";
        return WithWindow(async (window, folder, pane) =>
        {
            target = Path.Combine(folder.Path, "altra");
            window.ToggleRight();
            pane.SelectedPaths = [Path.Combine(folder.Path, "a.txt")];
            Click(window.MoveButton);
            await Until(() => Exists(folder, @"altra\a.txt"));
        }, new((_, _, _) => null, (_, _, _) => false, (_, _) => target));
    }

    [TestMethod]
    public Task GuideOpensOnlyTheFirstTime() => WithWindow(async (window, folder, _) =>
    {
        await TestUi.Settle();
        Assert.AreEqual(Visibility.Visible, window.Guide.Visibility);
        Assert.IsFalse(window.Body.IsEnabled, "dietro la guida non si deve poter fare nulla");
        Press(window.Guide.StartButton, Key.F7);
        await TestUi.Settle();
        Click(window.Guide.StartButton);
        Assert.AreEqual(Visibility.Collapsed, window.Guide.Visibility);
        Assert.IsTrue(window.Body.IsEnabled);
        window.SaveSession();
        Assert.IsTrue(Session.Load(Path.Combine(folder.Path, "sotto", "session.json")).GuideSeen);

        Click(window.GuideButton);
        Assert.AreEqual(Visibility.Visible, window.Guide.Visibility);
        Press(window.Guide, Key.Escape);
        Assert.AreEqual(Visibility.Collapsed, window.Guide.Visibility);
    }, null, guideSeen: false);

    [TestMethod]
    public Task LargestFilesButtonShowsItsSearchInTheBox() => WithWindow(async (window, _, pane) =>
    {
        window.ContentMode.IsChecked = true;
        window.SearchBox.Text = "non ancora cercato";
        Click(window.LargestButton);
        await Until(() => pane.IsSearching && !pane.IsBusy);

        Assert.IsTrue(window.NamesMode.IsChecked);
        Assert.AreEqual(0, window.Scope.SelectedIndex);
        Assert.AreEqual(Pane.LargestFiles, window.SearchBox.Text);
        Assert.AreEqual(Visibility.Collapsed, window.SendButton.Visibility);
        Assert.AreEqual((SortColumn.Size, true), (pane.Sort, pane.Descending));
    });

    [TestMethod]
    public Task PreviewFollowsTheSelectionOfTheActivePane() => WithWindow(async (window, folder, pane) =>
    {
        File.WriteAllText(Path.Combine(folder.Path, "altra", "c.txt"), "gamma");
        pane.SelectedPaths = [Path.Combine(folder.Path, "a.txt")];
        Assert.AreEqual(Visibility.Collapsed, window.PreviewPane.Visibility);
        window.LeftView.FocusList();

        Click(window.PreviewButton);
        Assert.AreEqual(Visibility.Visible, window.PreviewPane.Visibility);
        Assert.AreEqual("Chiudi anteprima", window.PreviewButton.Content);
        await Until(() => window.PreviewPane.TextContent.Text == "alfa");
        Assert.IsFalse(FocusManager.GetFocusedElement(window) is DependencyObject focused && window.PreviewPane.IsAncestorOf(focused), "i tasti devono agire sull'elenco");
        pane.SelectedPaths = [Path.Combine(folder.Path, "b.txt")];
        await Until(() => window.PreviewPane.TextContent.Text == "alfa beta");

        var right = (Pane)window.RightView.DataContext;
        await right.RefreshAsync();
        right.SelectedPaths = [Path.Combine(folder.Path, "altra", "c.txt")];
        window.Activate(right: true);
        await Until(() => window.PreviewPane.TextContent.Text == "gamma");
        right.SelectedPaths = [];
        Assert.AreEqual("Seleziona un file per vederlo qui.", window.PreviewPane.ReasonText.Text);

        Click(window.PreviewButton);
        Assert.AreEqual(Visibility.Collapsed, window.PreviewPane.Visibility);
        Assert.AreEqual(0, window.PreviewWidth.Width.Value);
    });

    [TestMethod]
    public Task SpaceOpensThePreviewButNotWhileTypingAName() => WithWindow(async (window, folder, pane) =>
    {
        window.LeftView.FocusList();
        await TestUi.Settle();
        var row = window.LeftView.List;
        row.RaiseEvent(new TextCompositionEventArgs(Keyboard.PrimaryDevice, new TextComposition(InputManager.Current, row, "a")) { RoutedEvent = TextCompositionManager.PreviewTextInputEvent });
        Press(row, Key.Space);
        Assert.AreEqual(Visibility.Collapsed, window.PreviewPane.Visibility, "lo spazio fa parte del nome che si sta cercando");
        await Task.Delay(1100);
        Press(row, Key.Space);
        Assert.AreEqual(Visibility.Visible, window.PreviewPane.Visibility);
        Press(row, Key.Space);
        Assert.AreEqual(Visibility.Collapsed, window.PreviewPane.Visibility);
    });

    /// <summary>Dopo ogni eliminazione tocca al file successivo: un tasto tenuto premuto svuoterebbe la cartella.</summary>
    [TestMethod]
    public Task AKeyHeldDownCountsOnce()
    {
        var asked = 0;
        return WithWindow(async (window, _, _) =>
        {
            window.LeftView.FocusList();
            var held = new KeyEventArgs(Keyboard.PrimaryDevice, PresentationSource.FromVisual(window), 0, Key.F7) { RoutedEvent = Keyboard.PreviewKeyDownEvent };
            typeof(KeyEventArgs).GetMethod("SetRepeat", BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(held, [true]);
            window.LeftView.List.RaiseEvent(held);
            await TestUi.Settle();
            Assert.AreEqual(0, asked);
            Assert.IsTrue(held.Handled);
            Press(window.LeftView.List, Key.F7);
            await Until(() => asked == 1);
        }, new((_, _, _) => { asked++; return null; }, (_, _, _) => false, (_, _) => null));
    }

    [TestMethod]
    public Task PressingTwiceInAHurryMovesTheFileOnce() => WithWindow(async (window, folder, pane) =>
    {
        pane.SelectedPaths = [Path.Combine(folder.Path, "a.txt")];
        Press(window.LeftView.List, Key.F6);
        pane.SelectedPaths = [Path.Combine(folder.Path, "a.txt"), Path.Combine(folder.Path, "b.txt")];
        Press(window.LeftView.List, Key.F6);
        StringAssert.StartsWith(window.Status.Text, "Aspetta", "un comando non eseguito va detto");
        pane.SelectedPaths = [Path.Combine(folder.Path, "a.txt")];
        await Until(() => pane.SelectedPaths is [var path] && path.EndsWith("b.txt"));
        Assert.IsTrue(Exists(folder, @"altra\a.txt"));
        Assert.HasCount(1, Directory.GetFiles(Path.Combine(folder.Path, "sotto", "registri")));
    });

    /// <summary>Copiando, il file resta dov'è: lo si può mandare subito anche da un'altra parte.</summary>
    [TestMethod]
    public Task WhileCopyingItCanBeCopiedElsewhere()
    {
        var asked = 0;
        return WithWindow((window, folder, pane) =>
        {
            pane.SelectedPaths = [Path.Combine(folder.Path, "a.txt")];
            Press(window.LeftView.List, Key.F5);
            window.ToggleRight();
            Press(window.LeftView.List, Key.F5);
            Assert.AreEqual(1, asked);
            return Task.CompletedTask;
        }, new((_, _, _) => null, (_, _, _) => false, (_, _) => { asked++; return null; }));
    }

    [TestMethod]
    public Task CopiesGoToTheBinAllTogetherAndComeBack() => WithWindow(async (window, folder, pane) =>
    {
        folder.Text("a (1).txt", "alfa");
        folder.Text("a (2).txt", "alfa");
        await pane.RefreshAsync();
        var bar = window.LeftView;
        Assert.AreEqual(Visibility.Collapsed, bar.CleanupBar.Visibility);
        Click(window.CleanupButton);
        Assert.AreEqual(Visibility.Visible, bar.CleanupBar.Visibility);
        Assert.AreEqual("Chiudi pulizia", window.CleanupButton.Content);
        RadioButton Group(CleanupGroup group) => bar.CleanupGroups.Children.OfType<RadioButton>().Single(b => b.Tag.Equals(group));
        await Until(() => Group(CleanupGroup.Copies) is { IsEnabled: true, Visibility: Visibility.Visible });
        Assert.AreEqual("Copie  2 · 8 byte", Group(CleanupGroup.Copies).Content);
        Assert.AreEqual(Visibility.Collapsed, Group(CleanupGroup.Pictures).Visibility, "un gruppo vuoto non serve");

        bar.List.Focus();
        Group(CleanupGroup.Copies).IsChecked = true;
        Assert.AreEqual(CleanupGroup.Copies, pane.Group);
        await TestUi.Settle();
        Assert.IsEmpty(pane.SelectedPaths, "scegliere un gruppo non seleziona nulla");
        StringAssert.Contains(bar.CleanupHint.Text, "originali restano");
        window.Width = 800;
        await TestUi.Settle();
        Assert.AreEqual("Copie  2", Group(CleanupGroup.Copies).Content, "in un pannello stretto il peso passa nel suggerimento");
        pane.SelectedPaths = [Path.Combine(folder.Path, "a (1).txt")];
        StringAssert.Contains(bar.CleanupHint.Text, "«a.txt»");

        bar.List.SelectAll();
        Click(window.DeleteButton);
        await Until(() => pane.Items.Count == 0 && window.UndoButton.IsEnabled);
        Assert.IsTrue(Exists(folder, "a.txt") && !Exists(folder, "a (1).txt") && !Exists(folder, "a (2).txt"));
        StringAssert.Contains(bar.EmptyText.Text, "gruppo");
        Click(window.UndoButton);
        await Until(() => pane.Items.Count == 2);
        Assert.AreEqual(CleanupGroup.Copies, pane.Group);

        await pane.SearchAsync("a", false);
        Assert.AreEqual(Visibility.Collapsed, bar.CleanupBar.Visibility);
        Assert.IsFalse(window.CleanupButton.IsEnabled);
        await pane.EndSearchAsync();
        Assert.AreEqual(Visibility.Visible, bar.CleanupBar.Visibility);
        Click(window.CleanupButton);
        Assert.AreEqual(Visibility.Collapsed, bar.CleanupBar.Visibility);
        Assert.IsGreaterThan(3, pane.Items.Count);
    });

    /// <summary>L'originale sta già andando nel cestino: buttando anche la copia non resterebbe nulla.</summary>
    [TestMethod]
    public Task TheLastCopyIsNotDeleted() => WithWindow(async (window, folder, pane) =>
    {
        folder.Text("a (1).txt", "alfa");
        await pane.RefreshAsync();
        Click(window.CleanupButton);
        await Until(() => pane.Groups.Any(g => g.Group == CleanupGroup.Copies));
        pane.SelectedPaths = [Path.Combine(folder.Path, "a.txt")];
        Click(window.DeleteButton);
        pane.ShowGroup(CleanupGroup.Copies, onlyOld: false);
        pane.SelectedPaths = [Path.Combine(folder.Path, "a (1).txt")];
        Click(window.DeleteButton);
        await Until(() => !Exists(folder, "a.txt") && window.UndoButton.IsEnabled);
        await Task.Delay(500);
        Assert.IsTrue(Exists(folder, "a (1).txt"));
    });

    [TestMethod]
    public Task SpaceStillPressesAButton() => WithWindow(async (window, folder, pane) =>
    {
        await pane.OpenAsync(Path.Combine(folder.Path, "altra"));
        await TestUi.Settle();
        Assert.IsTrue(window.LeftView.BackButton.Focus());
        Press(window.LeftView.BackButton, Key.Space);
        Assert.AreEqual(Visibility.Collapsed, window.PreviewPane.Visibility);
    });

    [TestMethod]
    public Task ExitWaitsForTheOperation()
    {
        var stay = true;
        return WithWindow(async (window, folder, pane) =>
        {
            Assert.IsTrue(await window.CanExitAsync());
            pane.SelectedPaths = [Path.Combine(folder.Path, "a.txt")];
            Click(window.CopyButton);
            await Until(() => window.Status.Text.StartsWith("Operazione in corso"));
            window.ShowStatus("un problema");
            StringAssert.Contains(window.Status.Text, "un problema", "un'altra operazione in corso non deve nasconderlo");
            Assert.IsFalse(await window.CanExitAsync());
            stay = false;
            Assert.IsTrue(await window.CanExitAsync());
            Assert.IsTrue(Exists(folder, @"altra\a.txt"));
            await Until(() => window.UndoButton.IsEnabled);
        }, new((_, _, _) => null, (_, _, _) => !stay, (_, _) => null));
    }

    /// <summary>È quello che fa l'app quando glielo chiede l'installazione.</summary>
    [TestMethod]
    public Task TheInstallerWaitsForTheOperationWithoutQuestions() => WithWindow(async (window, folder, pane) =>
    {
        pane.SelectedPaths = [Path.Combine(folder.Path, "a.txt")];
        // così premono i pulsanti gli strumenti di accessibilità: l'operazione esce dall'elenco dopo che chi aspetta è ripartito
        await window.Dispatcher.BeginInvoke(DispatcherPriority.Input, () => Click(window.CopyButton));
        await Until(() => window.Status.Text.StartsWith("Operazione in corso"));
        await window.WaitIdleAsync();
        Assert.IsTrue(Exists(folder, @"altra\a.txt"));
        await Until(() => window.UndoButton.IsEnabled);
    }, new((_, _, _) => null, (_, _, _) => throw new AssertFailedException("nessuna domanda"), (_, _) => null));

    [TestMethod]
    public Task PressingOnTheSelectionKeepsIt() => WithWindow(async (window, _, pane) =>
    {
        var list = window.LeftView.List;
        list.SelectAll();
        await TestUi.Settle();
        var row = (ListViewItem)list.ItemContainerGenerator.ContainerFromIndex(1);
        MouseButtonEventArgs Left(RoutedEvent e) => new(Mouse.PrimaryDevice, 0, MouseButton.Left) { RoutedEvent = e };
        row.RaiseEvent(Left(Mouse.PreviewMouseDownEvent));
        Assert.HasCount(pane.Items.Count, pane.SelectedPaths, "potrebbe essere l'inizio di un trascinamento");
        row.RaiseEvent(Left(Mouse.PreviewMouseUpEvent));
        Assert.HasCount(1, pane.SelectedPaths, "era solo un clic");
    });

    /// <summary>Con il fuoco vero della tastiera, come dopo Ctrl+clic su un secondo file.</summary>
    [TestMethod]
    public Task ReturningTheFocusKeepsTheWholeSelection() => WithWindow(async (window, _, pane) =>
    {
        window.Activate();
        var list = window.LeftView.List;
        list.SelectAll();
        await TestUi.Settle();
        ((ListViewItem)list.ItemContainerGenerator.ContainerFromIndex(1)).Focus();
        // Se l'ultimo comando viene dalla tastiera, WPF fa seguire la selezione al fuoco.
        typeof(InputManager).GetProperty(nameof(InputManager.MostRecentInputDevice))!.SetValue(InputManager.Current, Keyboard.PrimaryDevice);
        Assert.IsTrue(list.IsKeyboardFocusWithin, "serve il fuoco");
        window.LeftView.ReturnFocus();
        await TestUi.Settle();
        Assert.HasCount(pane.Items.Count, pane.SelectedPaths);
        window.LeftView.FocusList();
        await TestUi.Settle();
        Assert.HasCount(pane.Items.Count, pane.SelectedPaths);
        list.Choose(pane.Items[0]);
        Assert.HasCount(1, pane.SelectedPaths, "un clic sul primo dei selezionati lascia solo lui");
    });

    [TestMethod]
    public Task ShiftClickInsideTheSelectionShrinksIt() => WithWindow(async (window, folder, pane) =>
    {
        foreach (var name in new[] { "c.txt", "d.txt" }) File.WriteAllText(Path.Combine(folder.Path, name), "");
        await pane.RefreshAsync();
        await TestUi.Settle();
        var list = window.LeftView.List;
        string Names() => string.Join(" ", pane.SelectedPaths.Select(p => Path.GetFileName(p)).Order());
        Entry Item(string name) => pane.Items.Single(e => e.Name == name);
        list.Choose(Item("a.txt"));
        list.SelectTo(Item("d.txt"));
        Assert.AreEqual("a.txt b.txt c.txt d.txt", Names());
        list.SelectTo(Item("b.txt"));
        Assert.AreEqual("a.txt b.txt", Names());
        list.SelectTo(Item("c.txt"));
        Assert.AreEqual("a.txt b.txt c.txt", Names());
        list.Toggle(Item("b.txt"));
        Assert.AreEqual("a.txt c.txt", Names());
        list.SelectTo(Item("c.txt"));
        Assert.AreEqual("b.txt c.txt", Names());
    });

    [TestMethod]
    public Task NameQuestionChecksWhileTyping() => TestUi.Ui.InvokeAsync(() =>
    {
        var question = Question.ForName(null, "Rinomina il file", "foto.jpg", name => FileNames.Check(name, ["foto.jpg", "altra.jpg"], "foto.jpg", false));
        (question.Left, question.Top, question.WindowStartupLocation, question.ShowActivated) = (-5000, -5000, WindowStartupLocation.Manual, false);
        question.Show();
        try
        {
            Assert.AreEqual("foto", question.Answer.SelectedText);
            Assert.IsTrue(question.Yes.IsEnabled);
            question.Answer.Text = "altra.jpg";
            Assert.IsFalse(question.Yes.IsEnabled);
            Assert.AreNotEqual("", question.Problem.Text);
            question.Answer.Text = "mare.jpg";
            Assert.IsTrue(question.Yes.IsEnabled);
            Assert.AreEqual("", question.Problem.Text);
        }
        finally { question.Close(); }
    }).Task;

    [TestMethod]
    public Task ConfirmNeverDefaultsToYes() => TestUi.Ui.InvokeAsync(() =>
    {
        var question = Question.ForConfirm(null, "Eliminare?", "Testo", "Elimina");
        Assert.IsTrue(question.No.IsDefault && question.No.IsCancel && !question.Yes.IsDefault);
        Assert.AreEqual(Visibility.Collapsed, question.Answer.Visibility);
        question.Close();
    }).Task;
}

using System.Net;
using System.Net.Http;
using System.Windows;
using System.Windows.Controls;
using Scatto.Core;

namespace Scatto.Tests;

/// <summary>L'avviso di una versione nuova, dalla finestra.</summary>
public partial class MainWindowTests
{
    static Updates From(FakeGitHub github, TempFolder folder, string current = "1.1.0.0") =>
        new(new HttpClient(github), Version.Parse(current), Path.Combine(folder.Path, "sotto", "aggiornamento"));

    [TestMethod]
    public Task ANewVersionIsOfferedAndInstalledOnlyAfterAClick() => WithWindow(async (window, folder, _) =>
    {
        var github = new FakeGitHub();
        string? installed = null;
        var end = new TaskCompletionSource();
        window.Install = file => { installed = file; return end.Task; };
        window.StartUpdates(From(github, folder));
        Assert.AreEqual(Visibility.Collapsed, window.UpdateBar.Visibility);

        await window.CheckUpdatesIfDueAsync();
        Assert.AreEqual(Visibility.Visible, window.UpdateBar.Visibility);
        Assert.AreEqual("È disponibile FindAndFile 1.2.0.", window.UpdateText.Text);
        Assert.HasCount(1, github.Requests, "senza clic non si scarica nulla");

        Click(window.UpdateButton);
        await Until(() => installed is not null);
        Assert.IsTrue(File.Exists(installed));
        StringAssert.StartsWith(window.UpdateText.Text, "Sto installando");
        await window.CheckUpdatesIfDueAsync();
        Assert.IsTrue(File.Exists(installed), "un controllo non deve togliere il file mentre si installa");

        end.SetResult(); // l'installazione è finita, ma l'app è ancora qui: non è riuscita
        await Until(() => window.UpdateButton.Visibility == Visibility.Visible);
        StringAssert.Contains(window.Status.Text, "non è stato installato");
    });

    [TestMethod]
    public Task ChecksOnceADayAndRemindsAtTheNextStart() => WithWindow(async (window, folder, _) =>
    {
        var github = new FakeGitHub("v1.1.0");
        window.StartUpdates(From(github, folder));
        await window.CheckUpdatesIfDueAsync();
        await window.CheckUpdatesIfDueAsync();
        Assert.HasCount(1, github.Requests);
        Assert.AreEqual(Visibility.Collapsed, window.UpdateBar.Visibility);
        var file = Path.Combine(folder.Path, "sotto", "session.json");
        window.SaveSession();
        Assert.IsNotNull(Session.Load(file).LastCheck);
        window.StartUpdates(From(github, folder)); // riaperta poco dopo
        await window.CheckUpdatesIfDueAsync();
        Assert.HasCount(1, github.Requests);

        await window.CheckUpdatesAsync(asked: true);
        StringAssert.Contains(window.Status.Text, "Hai già l'ultima versione");
        github.Json = new FakeGitHub().Json;
        await window.CheckUpdatesAsync(asked: true);
        window.SaveSession();
        Assert.IsNull(Session.Load(file).LastCheck, "con un aggiornamento in attesa lo si ricorda al prossimo avvio");
        Click(window.UpdateLater);
        Assert.AreEqual(Visibility.Collapsed, window.UpdateBar.Visibility);
    });

    [TestMethod]
    public Task WithoutConnectionItSpeaksOnlyIfAsked() => WithWindow(async (window, folder, _) =>
    {
        var github = new FakeGitHub { Code = HttpStatusCode.ServiceUnavailable };
        window.StartUpdates(From(github, folder));
        var before = window.Status.Text;
        await window.CheckUpdatesIfDueAsync();
        Assert.AreEqual(before, window.Status.Text);
        await window.CheckUpdatesIfDueAsync();
        Assert.HasCount(1, github.Requests, "riprova dopo un'ora, non subito");
        await window.CheckUpdatesAsync(asked: true);
        StringAssert.Contains(window.Status.Text, "GitHub");
    });

    [TestMethod]
    public Task ACheckInProgressDoesNotTouchTheUpdate() => WithWindow(async (window, folder, _) =>
    {
        var github = new FakeGitHub();
        var end = new TaskCompletionSource();
        window.Install = _ => end.Task;
        window.StartUpdates(From(github, folder));
        await window.CheckUpdatesIfDueAsync();
        github.Wait = new();
        var check = window.CheckUpdatesAsync(asked: true);
        Click(window.UpdateButton);
        await Until(() => window.UpdateText.Text.StartsWith("Sto installando"));
        github.Wait.SetResult();
        await check;
        StringAssert.StartsWith(window.UpdateText.Text, "Sto installando");
        Assert.AreEqual(Visibility.Collapsed, window.UpdateButton.Visibility);
        end.SetResult();
        await Until(() => window.UpdateButton.Visibility == Visibility.Visible);
    });

    [TestMethod]
    public Task WaitsForTheFilesAndCanStillBeCancelled()
    {
        var answers = new Queue<bool>([false, true, true]);
        return WithWindow(async (window, folder, pane) =>
        {
            var installs = 0;
            window.Install = _ => { installs++; return Task.CompletedTask; };
            window.StartUpdates(From(new(), folder));
            await window.CheckUpdatesIfDueAsync();
            var copy = new TaskCompletionSource();
            _ = window.Track(copy.Task);

            Click(window.UpdateButton); // no: resta tutto com'è
            await Until(() => answers.Count == 2 && window.UpdateButton.Visibility == Visibility.Visible);
            Click(window.UpdateButton); // sì, poi ci ripensa
            await Until(() => answers.Count == 1);
            StringAssert.StartsWith(window.UpdateText.Text, "Aspetto la fine");
            Click(window.UpdateLater);
            await Until(() => window.UpdateButton.Visibility == Visibility.Visible);
            Click(window.UpdateButton);
            await Until(() => answers.Count == 0);
            await Task.Delay(250);
            Assert.AreEqual(0, installs, "la copia non è finita");
            copy.SetResult();
            await Until(() => installs == 1);
        }, new((_, _, _) => null, (_, _, _) => answers.Dequeue(), (_, _) => null));
    }

    [TestMethod]
    public Task TheMenuSaysWhatAFileIs() => WithWindow(async (window, folder, pane) =>
    {
        pane.SelectedPaths = [Path.Combine(folder.Path, "a.txt")];
        var menu = (ContextMenu)window.Resources["ListMenu"];
        var item = menu.Items.OfType<MenuItem>().Single(i => i.Header is "Che cos'è questo file?");
        menu.RaiseEvent(new RoutedEventArgs(ContextMenu.OpenedEvent));
        Assert.IsTrue(item.IsEnabled);
        item.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
        Question? Answer() => Application.Current.Windows.OfType<Question>().FirstOrDefault(q => q.Title == "a.txt" && q.IsVisible);
        await Until(() => Answer() is not null);
        var answer = Answer()!;
        StringAssert.Contains(answer.Text.Text, "Programma: non lo so");
        StringAssert.Contains(answer.Problem.Text, "nome del file");
        answer.Close();

        pane.SelectedPaths = [Path.Combine(folder.Path, "altra")];
        menu.RaiseEvent(new RoutedEventArgs(ContextMenu.OpenedEvent));
        Assert.IsFalse(item.IsEnabled, "vale per i file, non per le cartelle");
    });

    [TestMethod]
    public Task TheMenuShowsAFileOrAFolderInExplorer() => WithWindow(async (window, folder, pane) =>
    {
        var menu = (ContextMenu)window.Resources["ListMenu"];
        MenuItem Open(params string[] names)
        {
            pane.SelectedPaths = [.. names.Select(n => Path.Combine(folder.Path, n))];
            menu.RaiseEvent(new RoutedEventArgs(ContextMenu.OpenedEvent));
            return menu.Items.OfType<MenuItem>().Single(i => i.Header is "Mostra in Esplora file");
        }

        var item = Open("b.txt");
        File.Delete(Path.Combine(folder.Path, "b.txt")); // sparito a menu aperto
        item.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent)); // con Windows vero: non apre niente
        await Until(() => window.Status.Text.EndsWith("Windows non trova questo elemento."));

        var shown = new List<string>();
        window.ShowInExplorer = path => { lock (shown) shown.Add(path); return true; };
        foreach (var name in new[] { "a.txt", "altra" })
        {
            Open(name).RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
            await Until(() => { lock (shown) return shown.LastOrDefault() == Path.Combine(folder.Path, name); });
        }
        Assert.IsFalse(Open("a.txt", "altra").IsEnabled, "vale per un elemento solo");
        Assert.IsFalse(Open().IsEnabled);
    });

    [TestMethod]
    public Task ADamagedDownloadIsNotInstalled() => WithWindow(async (window, folder, _) =>
    {
        var github = new FakeGitHub();
        window.Install = _ => throw new AssertFailedException("non andava installato");
        window.StartUpdates(From(github, folder));
        await window.CheckUpdatesIfDueAsync();
        github.File = new byte[200_000];
        Click(window.UpdateButton);
        await Until(() => window.Status.Text.Contains("rovinato"));
        Assert.AreEqual(Visibility.Visible, window.UpdateButton.Visibility, "si può riprovare");
    });

    [TestMethod]
    public Task TheGuideTurnsTheCheckOff() => WithWindow(async (window, folder, _) =>
    {
        var github = new FakeGitHub();
        window.StartUpdates(From(github, folder));
        await window.CheckUpdatesIfDueAsync();
        Assert.IsEmpty(github.Requests, "prima della guida l'utente non sa ancora del controllo");

        Assert.IsTrue(window.Guide.NotifyUpdates.IsChecked);
        window.Guide.NotifyUpdates.IsChecked = false;
        window.Guide.NotifyUpdates.RaiseEvent(new RoutedEventArgs(CheckBox.ClickEvent));
        Click(window.Guide.StartButton);
        await window.CheckUpdatesIfDueAsync();
        Assert.IsEmpty(github.Requests);
        window.SaveSession();
        Assert.IsFalse(Session.Load(Path.Combine(folder.Path, "sotto", "session.json")).CheckUpdates);

        Click(window.GuideButton);
        Assert.IsFalse(window.Guide.NotifyUpdates.IsChecked);
        Click(window.Guide.CheckNow);
        await Until(() => window.UpdateBar.Visibility == Visibility.Visible);
        Assert.AreEqual(Visibility.Collapsed, window.Guide.Visibility);
    }, null, guideSeen: false);
}

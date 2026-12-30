using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;
using Scatto.Core;

namespace Scatto;

/// <summary>I comandi sui file: barra, tasti, menu, trascinamento, e la riga in basso che spiega.</summary>
public partial class MainWindow
{
    readonly JobRunner runner;
    readonly Dialogs dialogs;
    readonly FileCommands commands;
    readonly DispatcherTimer messageTimer = new();
    CommandState state = null!;
    string? message, dropHint;
    Place? favoriteUnderMenu;
    bool guideSeen, isProblem;
    int wasRunning;
    readonly List<Task> active = [];
    IReadOnlyList<string>? menuPaths; // il menu agisce su ciò che era selezionato quando si è aperto

    void StartCommands()
    {
        commands.Said += ShowStatus;
        runner.Changed += () =>
        {
            if (runner.Running > wasRunning && !isProblem) message = null; // comincia altro: l'esito di prima è superato
            wasRunning = runner.Running;
            UpdateCommands();
        };
        messageTimer.Tick += (_, _) => { if (IsVisible) ClearMessage(); };
        ((ContextMenu)Resources["ListMenu"]).Closed += (_, _) => Dispatcher.BeginInvoke(() => menuPaths = null, DispatcherPriority.Background); // dopo il clic sulla voce
        foreach (var view in new[] { LeftView, RightView })
        {
            view.List.ContextMenu = (ContextMenu)Resources["ListMenu"];
            view.PreviewMouseDown += (_, _) => ClearMessage(); // l'utente è passato ad altro: torna l'aiuto
            view.DropHint += ShowDropHint;
            view.Dropped += DropFiles;
        }
        Guide.Closed += () =>
        {
            Body.IsEnabled = guideSeen = true;
            FocusSearch();
            saveTimer.Start();
        };
        Guide.UpdatesChosen += on => { checkUpdates = on; saveTimer.Start(); };
        Guide.UpdatesRequested += async () => await CheckUpdatesAsync(asked: true);
        Loaded += (_, _) => { if (!guideSeen) OpenGuide(); };
    }

    // La riga in basso

    public void ShowStatus(string text, bool isProblem = true)
    {
        this.isProblem = isProblem;
        message = isProblem ? "⚠  " + text : text;
        messageTimer.Stop();
        messageTimer.Interval = TimeSpan.FromSeconds(isProblem ? 30 : 12);
        messageTimer.Start();
        UpdateHelp();
    }

    void ClearMessage()
    {
        messageTimer.Stop();
        message = null;
        UpdateHelp();
    }

    void ShowDropHint(string? text)
    {
        if (text == dropHint) return;
        dropHint = text;
        UpdateHelp();
    }

    void UpdateHelp() => Status.Text = dropHint
        ?? message
        ?? (runner.Running == 0 ? state.Hint : T((runner.Running == 1 ? "Operazione" : $"{runner.Running} operazioni") + " in corso… Intanto puoi continuare a usare FindAndFile.",
            (runner.Running == 1 ? "Operation" : $"{runner.Running} operations") + " in progress… You can keep using FindAndFile in the meantime."));

    void UpdateCommands()
    {
        state = CommandState.For(current.ActivePane, !current.RightVisible ? null : current.RightActive ? current.Left : current.Right, otherIsRight: !current.RightActive);
        (CopyButton.Content, MoveButton.Content) = (state.CopyText, state.MoveText);
        CopyButton.IsEnabled = MoveButton.IsEnabled = DeleteButton.IsEnabled = state.HasSelection;
        RenameButton.IsEnabled = state.CanRename;
        NewFolderButton.IsEnabled = NewFileButton.IsEnabled = state.CanCreate;
        UndoButton.Content = runner.Last?.UndoText ?? T("Annulla", "Undo");
        UndoButton.IsEnabled = runner.Last is not null;
        PanesButton.Content = current.RightVisible ? T("Un pannello", "One pane") : T("Due pannelli", "Two panes");
        CleanupButton.Content = current.ActivePane.IsCleaning ? T("Chiudi pulizia", "Close cleanup") : T("Fai pulizia", "Clean up");
        CleanupButton.IsEnabled = current.ActivePane is { IsSearching: false, Folder.Length: > 0 };
        UpdateHelp();
        ShowPreview();
    }

    // Comandi. Il fuoco torna subito all'elenco: dopo un pulsante i tasti devono agire sui file.

    void OnCopy(object sender, RoutedEventArgs e) => Transfer(JobKind.Copy);
    void OnMove(object sender, RoutedEventArgs e) => Transfer(JobKind.Move);
    void OnRename(object sender, RoutedEventArgs e) => Rename();
    void OnDelete(object sender, RoutedEventArgs e) => Recycle();
    void OnUndo(object sender, RoutedEventArgs e) => Undo();
    void OnNewFolder(object sender, RoutedEventArgs e) => Create(commands.NewFolderAsync);
    void OnNewFile(object sender, RoutedEventArgs e) => Create(commands.NewFileAsync);
    void OnPanes(object sender, RoutedEventArgs e) => ToggleRight();
    void OnCleanup(object sender, RoutedEventArgs e)
    {
        current.ActivePane.ToggleCleanup();
        ActiveView.ReturnFocus();
    }

    void OnPreview(object sender, RoutedEventArgs e)
    {
        TogglePreview();
        ActiveView.ReturnFocus();
    }

    void TogglePreview()
    {
        var open = PreviewPane.Visibility != Visibility.Visible;
        PreviewPane.Visibility = open ? Visibility.Visible : Visibility.Collapsed;
        PreviewWidth.Width = open ? new GridLength(1, GridUnitType.Star) : new GridLength(0);
        PreviewButton.Content = open ? T("Chiudi anteprima", "Close preview") : T("Anteprima", "Preview");
        if (open) ShowPreview();
        else PreviewPane.Show(null, 0); // libera la memoria
    }

    void ShowPreview()
    {
        if (PreviewPane.Visibility != Visibility.Visible) return;
        var pane = current.ActivePane;
        var paths = pane.SelectedPaths;
        var entry = paths.Count == 1 ? pane.Items.FirstOrDefault(e => e.Path.Equals(paths[0], StringComparison.OrdinalIgnoreCase)) : null;
        if (paths.Count == 1 && entry is null) return; // l'elenco è già cambiato e la selezione sta per farlo
        PreviewPane.Show(entry, paths.Count);
    }

    void OnGuide(object sender, RoutedEventArgs e) => OpenGuide();

    IReadOnlyList<string> Selected => menuPaths ?? current.ActivePane.SelectedPaths;

    /// <summary>Un comando può essere fatto di più operazioni, con domande in mezzo: "Esci" deve aspettarlo tutto.</summary>
    internal async Task Track(Task command)
    {
        active.Add(command);
        try { await command; }
        finally { active.Remove(command); }
    }

    readonly HashSet<string> busy = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Chi va di fretta preme due volte: finché un elemento non se n'è andato, un secondo comando su di lui non ha senso.</summary>
    async Task Once(IReadOnlyList<string> paths, Func<IReadOnlyList<string>, Task> command)
    {
        if (paths.Any(busy.Contains))
        {
            ShowStatus(T("Aspetta: sto ancora spostando o eliminando qualcosa di ciò che hai selezionato. Non ho fatto altro.", "Wait: something you selected is still being moved or deleted. Nothing else was done."), isProblem: false);
            return;
        }
        busy.UnionWith(paths);
        try { await Track(command(paths)); }
        finally { busy.ExceptWith(paths); }
    }

    async void Transfer(JobKind kind)
    {
        ActiveView.ReturnFocus();
        Task Run(IReadOnlyList<string> paths) => commands.TransferAsync(kind, paths, state.Destination, current.ActivePane.Folder);
        await (kind == JobKind.Copy ? Track(Run(Selected)) : Once(Selected, Run)); // chi copia può volerlo anche altrove
    }

    async void Rename()
    {
        ActiveView.ReturnFocus();
        if (state.CanRename) await Track(commands.RenameAsync(Selected[0]));
    }

    async void Recycle()
    {
        ActiveView.ReturnFocus();
        await Once(Selected, paths => UnlessLastCopy(paths, commands.RecycleAsync));
    }

    async void DeleteForever() => await Once(Selected, paths => UnlessLastCopy(paths, commands.DeleteAsync));

    async Task UnlessLastCopy(IReadOnlyList<string> paths, Func<IReadOnlyList<string>, Task> delete)
    {
        var pane = current.ActivePane;
        if (await pane.CopiesCanGoAsync(paths, [.. busy.Except(paths, StringComparer.OrdinalIgnoreCase)]))
        {
            await delete(paths);
            return;
        }
        ShowStatus(T("Non ho eliminato nulla: qualche originale non c'è più, sta per andarsene o è cambiato. Ho aggiornato l'elenco, ricontrolla le copie.", "Nothing was deleted: some originals are gone, are about to go or have changed. The list has been updated, check the copies again."));
        await pane.RefreshAsync();
    }

    async void Undo()
    {
        ActiveView.ReturnFocus();
        await Track(commands.UndoAsync());
    }

    async void Create(Func<string, Task> create)
    {
        ActiveView.ReturnFocus();
        if (state.CanCreate) await Track(create(current.ActivePane.Folder));
    }

    void CopyToClipboard(bool cut)
    {
        var paths = Selected;
        if (paths.Count == 0) return;
        if (!FileData.ToClipboard(paths, cut)) ShowStatus(T("Un altro programma sta usando gli appunti. Riprova.", "Another program is using the clipboard. Try again."));
        else ShowStatus(T($"{(paths.Count == 1 ? $"«{FileOperations.NameOf(paths[0])}» è pronto" : $"{Number(paths.Count)} elementi sono pronti")} " +
            $"per essere {(cut ? "spostat" : "copiat")}{(paths.Count == 1 ? "o" : "i")}: apri la cartella di destinazione e premi Ctrl+V.",
            $"{(paths.Count == 1 ? $"“{FileOperations.NameOf(paths[0])}” is" : $"{Number(paths.Count)} items are")} ready to be {(cut ? "moved" : "copied")}: open the destination folder and press Ctrl+V."), isProblem: false);
    }

    async void Paste()
    {
        var (paths, cut) = FileData.FromClipboard();
        if (paths.Count == 0) ShowStatus(T("Non ci sono file da incollare: prima selezionali e premi Ctrl+C.", "There are no files to paste: select them first and press Ctrl+C."), isProblem: false);
        else if (!state.CanCreate) ShowStatus(T("Per incollare apri prima una cartella: ora vedi i risultati di una ricerca.", "To paste, open a folder first: you are looking at search results."), isProblem: false);
        else
        {
            var transfer = commands.TransferAsync(cut ? JobKind.Move : JobKind.Copy, paths, current.ActivePane.Folder);
            await Track(transfer);
            // Intanto l'utente può aver copiato altro: quello resta.
            if (cut && transfer.Result && FileData.FromClipboard().Paths.SequenceEqual(paths)) FileData.ClearClipboard();
        }
    }

    /// <summary>Vero se il tasto era un comando sui file.</summary>
    bool HandleFileKey(Key key, ModifierKeys modifiers, bool held)
    {
        // In una casella di testo Canc, Ctrl+C e gli altri valgono per il testo.
        var typing = Keyboard.FocusedElement is TextBox;
        var inList = !typing && ActiveView.IsKeyboardFocusWithin;
        Action? action = (modifiers, key) switch
        {
            (ModifierKeys.None, Key.F1) => OpenGuide,
            (ModifierKeys.None, Key.F2) => Rename,
            (ModifierKeys.None, Key.F5) => () => Transfer(JobKind.Copy),
            (ModifierKeys.None, Key.F6) => () => Transfer(JobKind.Move),
            (ModifierKeys.None, Key.F7) => () => Create(commands.NewFolderAsync),
            (ModifierKeys.None, Key.Space) when ActiveView.List.IsKeyboardFocusWithin && !ActiveView.IsTypingName => TogglePreview,
            (ModifierKeys.Control, Key.PageDown) => () => PreviewPane.ScrollPage(down: true),
            (ModifierKeys.Control, Key.PageUp) => () => PreviewPane.ScrollPage(down: false),
            (ModifierKeys.None, Key.Delete) when inList => Recycle,
            (ModifierKeys.Shift, Key.Delete) when inList => DeleteForever,
            (ModifierKeys.Control, Key.C) when inList => () => CopyToClipboard(cut: false),
            (ModifierKeys.Control, Key.X) when inList => () => CopyToClipboard(cut: true),
            (ModifierKeys.Control, Key.V) when !typing => Paste,
            (ModifierKeys.Control, Key.Z) when !typing => Undo,
            _ => null,
        };
        // Un tasto tenuto premuto vale una volta sola: dopo ogni eliminazione tocca al file successivo, e svuoterebbe la cartella.
        if (!held || key is Key.PageDown or Key.PageUp) action?.Invoke();
        return action is not null;
    }

    // Menu del tasto destro

    void OnListMenuOpened(object sender, RoutedEventArgs e)
    {
        var menu = (ContextMenu)sender;
        menuPaths = current.ActivePane.SelectedPaths;
        var only = Selected.Count == 1 ? current.ActivePane.Items.FirstOrDefault(i => i.Path == Selected[0]) : null;
        foreach (var item in menu.Items.OfType<MenuItem>())
            item.IsEnabled = item.Tag switch
            {
                "one" => Selected.Count == 1,
                "some" => Selected.Count > 0,
                "paste" => state.CanCreate && FileData.FromClipboard().Paths.Count > 0,
                "here" => state.CanCreate,
                "folder" => only is { IsFolder: true },
                "file" => only is { IsFolder: false },
                _ => Selected.Count > 0 || state.CanCreate,
            };
    }

    async void OnMenuOpen(object sender, RoutedEventArgs e)
    {
        if (current.ActivePane.Items.FirstOrDefault(i => i.Path == Selected[0]) is { } entry) await current.ActivePane.ActivateAsync(entry);
    }

    async void OnMenuReveal(object sender, RoutedEventArgs e)
    {
        if (current.ActivePane.Items.FirstOrDefault(i => i.Path == Selected[0]) is { } entry) await current.ActivePane.RevealAsync(entry);
    }

    /// <summary>Falso se Windows non trova l'elemento. Sostituibile nelle prove, per non aprire finestre vere.</summary>
    internal Func<string, bool> ShowInExplorer { get; set; } = ShellMenu.ShowInExplorer;

    async void OnMenuExplorer(object sender, RoutedEventArgs e)
    {
        var path = Selected[0];
        if (!await Task.Run(() => ShowInExplorer(path))) ShowStatus(T("Windows non trova questo elemento.", "Windows cannot find this item."));
    }

    void OnMenuCut(object sender, RoutedEventArgs e) => CopyToClipboard(cut: true);
    void OnMenuCopy(object sender, RoutedEventArgs e) => CopyToClipboard(cut: false);
    void OnMenuPaste(object sender, RoutedEventArgs e) => Paste();
    void OnMenuFavorite(object sender, RoutedEventArgs e) => ToggleFavorite(Selected[0]);

    async void OnMenuIdentify(object sender, RoutedEventArgs e)
    {
        if (current.ActivePane.Items.FirstOrDefault(i => i.Path == Selected[0]) is not { } entry) return;
        var type = await ShellTypes.GetAsync(entry);
        var (text, note) = await Task.Run(() => (FileIdentifier.ForThisPc(StoreApps.NameOf).Identify(entry.Path, type.Name).Describe(), OnlineLookup.Explain(entry.Path)));
        if (Question.ForInfo(this, entry.Name, text, note, T("Cerca online", "Search online")).ShowDialog() != true) return;
        try
        {
            var url = await Task.Run(() => OnlineLookup.UrlAsync(entry.Path, default));
            Process.Start(new ProcessStartInfo(url.AbsoluteUri) { UseShellExecute = true });
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or Win32Exception)
        {
            ShowStatus(T("Non riesco a leggere il file, o ad aprire il browser.", "The file could not be read, or the browser could not be opened."));
        }
    }

    void OnMenuProperties(object sender, RoutedEventArgs e) => WithShellMenu(menu => menu.ShowProperties());

    void OnMenuWindows(object sender, RoutedEventArgs e)
    {
        var (place, paths) = (PointToScreen(Mouse.GetPosition(this)), Selected);
        // Dopo la chiusura del nostro menu, o i due si contenderebbero il mouse.
        Dispatcher.BeginInvoke(() =>
        {
            menuPaths = paths;
            WithShellMenu(menu =>
            {
                switch (menu.Show((int)place.X, (int)place.Y))
                {
                    case "delete": Recycle(); break;
                    case "rename": Rename(); break;
                    case "cut": CopyToClipboard(cut: true); break;
                    case "copy": CopyToClipboard(cut: false); break;
                    case "paste": Paste(); break;
                }
            });
            menuPaths = null;
        }, DispatcherPriority.Background);
    }

    /// <summary>Senza una selezione vale per la cartella aperta.</summary>
    void WithShellMenu(Action<ShellMenu> use)
    {
        using var menu = ShellMenu.For(new WindowInteropHelper(this).Handle, Selected.Count > 0 ? Selected : [current.ActivePane.Folder]);
        if (menu is null) ShowStatus(Selected.Count > 1 ? T("Windows lo permette solo per elementi della stessa cartella.", "Windows allows this only for items in the same folder.") : T("Windows non trova questo elemento.", "Windows cannot find this item."));
        else use(menu);
    }

    void OnFavoriteMenu(object sender, ContextMenuEventArgs e)
    {
        favoriteUnderMenu = (e.OriginalSource as FrameworkElement)?.DataContext as Place;
        e.Handled = favoriteUnderMenu is null;
    }

    void OnRemoveFavorite(object sender, RoutedEventArgs e) => ToggleFavorite(favoriteUnderMenu!.Path);

    // Trascinamento sulla barra laterale

    void OnPlaceDragOver(object sender, DragEventArgs e)
    {
        var place = (Button)sender;
        var kind = FileData.Over(e, (string)place.Tag, out var paths);
        if (kind is not null) place.SetResourceReference(BackgroundProperty, "SubtleFillColorSecondaryBrush");
        ShowDropHint(kind is null ? null : DropRules.Describe(kind.Value, paths.Count, (string)place.Tag));
    }

    void OnPlaceDragLeave(object sender, DragEventArgs e)
    {
        ((Button)sender).Background = Brushes.Transparent;
        ShowDropHint(null);
    }

    void OnPlaceDrop(object sender, DragEventArgs e)
    {
        OnPlaceDragLeave(sender, e);
        if (FileData.Over(e, (string)((Button)sender).Tag, out var paths) is { } kind) DropFiles(kind, paths, (string)((Button)sender).Tag);
        e.Effects = DragDropEffects.None; // sposta Scatto: chi ha dato i file non deve cancellarli
    }

    void DropFiles(JobKind kind, IReadOnlyList<string> paths, string target)
    {
        if (FileData.Dragging is null && paths.All(p => CloudFolders.IsInside(p, [Path.GetTempPath()])))
        {
            // Un archivio estrae in una cartella temporanea e la cancella appena il rilascio finisce: qui bisogna aspettare.
            var frame = new DispatcherFrame();
            _ = Wait();
            Dispatcher.PushFrame(frame);
            async Task Wait()
            {
                try { await Track(commands.TransferAsync(kind, paths, target)); }
                finally { frame.Continue = false; }
            }
            return;
        }
        // Dopo il rilascio: una domanda all'utente non deve tenere fermo il programma da cui arrivano i file.
        Dispatcher.BeginInvoke(async () => await Track(commands.TransferAsync(kind, paths, target)));
    }

    // Guida e uscita

    void OpenGuide()
    {
        Body.IsEnabled = false;
        Guide.Open(checkUpdates);
    }

    /// <summary>Falso se c'è un'operazione in corso e l'utente preferisce restare; altrimenti ne aspetta la fine.</summary>
    internal async Task<bool> CanExitAsync(CancellationToken ct = default)
    {
        if (active.Count == 0 && runner.Running == 0) return true;
        if (!dialogs.Confirm(T("C'è un'operazione in corso", "An operation is in progress"), T("Sto ancora lavorando sui tuoi file. Se confermi, FindAndFile si chiude da solo appena ha finito.", "Your files are still being processed. If you confirm, FindAndFile will close by itself as soon as it is done."), T("Esci alla fine", "Exit when done"))) return false;
        await WaitIdleAsync(ct);
        return true;
    }

    internal async Task WaitIdleAsync(CancellationToken ct = default)
    {
        // Aspettare direttamente le operazioni può girare a vuoto per sempre: una già finita esce dall'elenco un attimo dopo.
        while (active.Count > 0 || runner.Running > 0) await Task.Delay(100, ct);
    }
}

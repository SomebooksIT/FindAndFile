using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using Scatto.Core;

namespace Scatto;

/// <summary>Mostra un Pane e ne traduce tasti e clic in comandi.</summary>
public partial class PaneView : UserControl
{
    bool updating, updatingGroups;
    string shownContent = "";
    bool keepPosition;
    HashSet<string> shownSelection = [];

    public PaneView()
    {
        InitializeComponent();
        if (!Italian) ModifiedColumn.Width = 145; // "yesterday 10:45 PM"
        foreach (var (group, _) in GroupNames.Reverse())
        {
            var button = new RadioButton { Tag = group, Style = (Style)FindResource(typeof(ToggleButton)), Margin = new(0, 0, 2, 4) };
            button.Checked += OnGroupChosen;
            CleanupGroups.Children.Insert(0, button);
        }
        List.SizeChanged += (_, _) =>
        {
            FitColumns();
            if (Pane is { IsCleaning: true } pane) UpdateCleanup(pane);
        };
        PathBox.SizeChanged += (_, _) => { if (!PathBox.IsKeyboardFocused) ShowPath(PathBox.Text); };
        DataContextChanged += (_, e) =>
        {
            if (e.OldValue is Pane old) old.PropertyChanged -= OnPaneChanged;
            if (e.NewValue is not Pane pane) return;
            pane.PropertyChanged += OnPaneChanged;
            shownContent = "";
            foreach (var name in new[] { nameof(Pane.IsSearching), nameof(Pane.Folder), nameof(Pane.Items), nameof(Pane.SelectedPaths), nameof(Pane.Notice), nameof(Pane.Coverage), nameof(Pane.CanIncludeAll), nameof(Pane.Sort), nameof(Pane.CanGoBack), nameof(Pane.Groups) })
                Update(pane, name);
        };
    }

    public event Action? Activated;
    public event Action? OtherPaneRequested;
    /// <summary>Che cosa succede rilasciando qui; null quando non succede più nulla.</summary>
    public event Action<string?>? DropHint;
    internal event Action<JobKind, IReadOnlyList<string>, string>? Dropped;

    Pane? Pane => DataContext as Pane;

    public bool IsActive
    {
        set
        {
            // Il segno accanto al percorso non affida l'informazione al solo colore.
            ActiveMark.Visibility = value ? Visibility.Visible : Visibility.Hidden;
            Frame.SetResourceReference(Border.BorderBrushProperty, value ? "AccentFillColorDefaultBrush" : "ControlStrokeColorDefaultBrush");
        }
    }

    public void EditPath()
    {
        PathBox.Focus();
        PathBox.SelectAll();
    }

    /// <summary>Porta il fuoco sull'elemento selezionato, o sul primo.</summary>
    public void FocusList()
    {
        var item = List.SelectedItem ?? (List.Items.Count > 0 ? List.Items[0] : null);
        if (item is null)
        {
            List.Focus();
            return;
        }
        if (List.SelectedItem is null) List.SelectedItem = item;
        List.ScrollIntoView(item);
        List.UpdateLayout();
        if (List.ItemContainerGenerator.ContainerFromItem(item) is ListViewItem container) List.FocusRow(container);
        else List.Focus();
    }

    /// <summary>Come FocusList, ma senza selezionare nulla: dopo un'eliminazione un altro Canc colpirebbe il primo della lista.</summary>
    public void ReturnFocus()
    {
        if (List.IsKeyboardFocusWithin) return;
        if (List.SelectedItem is null) List.Focus();
        else FocusList();
    }

    void OnPaneChanged(object? sender, PropertyChangedEventArgs e) => Update((Pane)sender!, e.PropertyName);

    void Update(Pane pane, string? property)
    {
        switch (property)
        {
            case nameof(Pane.Folder):
                if (!PathBox.IsKeyboardFocused) ShowPath(pane.Folder);
                break;
            case nameof(Pane.Items):
                var content = pane.IsSearching ? "?" + pane.Search : $"{pane.Folder}|{pane.Group}|{pane.OnlyOld}";
                keepPosition = content == shownContent; // stessa cartella riletta, o stessa ricerca che si completa
                var sameFolder = !pane.IsSearching && shownContent.StartsWith(pane.Folder + "|", StringComparison.Ordinal);
                shownContent = content;
                updating = true;
                var focused = List.IsKeyboardFocusWithin;
                List.ItemsSource = pane.Items;
                if (!keepPosition && List.Items.Count > 0) List.ScrollIntoView(List.Items[0]);
                updating = false;
                if (focused) Dispatcher.BeginInvoke(keepPosition || sameFolder ? RestoreFocus : MoveFocusToList, DispatcherPriority.Input);
                UpdateCount(pane);
                break;
            case nameof(Pane.SelectedPaths):
                Select(pane.SelectedPaths);
                UpdateCleanupHint(pane);
                break;
            case nameof(Pane.Groups) or nameof(Pane.IsComparing):
                UpdateCleanup(pane);
                break;
            case nameof(Pane.Total) or nameof(Pane.IsBusy):
                UpdateCount(pane);
                break;
            case nameof(Pane.Notice):
                NoticeText.Text = pane.Notice ?? "";
                NoticeBar.Visibility = pane.Notice is null ? Visibility.Collapsed : Visibility.Visible;
                break;
            case nameof(Pane.Coverage):
                CoverageText.Text = pane.Coverage ?? "";
                CoverageBar.Visibility = string.IsNullOrEmpty(pane.Coverage) ? Visibility.Collapsed : Visibility.Visible;
                break;
            case nameof(Pane.CanIncludeAll):
                IncludeAllButton.Visibility = pane.CanIncludeAll ? Visibility.Visible : Visibility.Collapsed;
                break;
            case nameof(Pane.IsSearching):
                var folderColumn = (GridViewColumn)Resources["FolderColumn"];
                var (shown, hidden, index) = pane.IsSearching ? (folderColumn, TypeColumn, 1) : (TypeColumn, folderColumn, 2);
                Columns.Columns.Remove(hidden);
                if (!Columns.Columns.Contains(shown)) Columns.Columns.Insert(index, shown);
                FitColumns();
                UpdateCleanup(pane);
                break;
            case nameof(Pane.Sort) or nameof(Pane.Descending):
                foreach (var (column, title, sort) in Headers())
                    column.Header = title + (sort != pane.Sort ? "" : pane.Descending ? "  ↓" : "  ↑");
                break;
            case nameof(Pane.CanGoBack) or nameof(Pane.CanGoForward):
                (BackButton.IsEnabled, ForwardButton.IsEnabled) = (pane.CanGoBack, pane.CanGoForward);
                break;
        }
    }

    IEnumerable<(GridViewColumn Column, string Title, SortColumn Sort)> Headers() =>
    [
        (NameColumn, T("Nome", "Name"), SortColumn.Name), (SizeColumn, T("Dimensione", "Size"), SortColumn.Size),
        (TypeColumn, T("Tipo", "Type"), SortColumn.Type), (ModifiedColumn, T("Data modifica", "Date modified"), SortColumn.Modified),
    ];

    /// <summary>Il nome occupa lo spazio lasciato dalle altre colonne.</summary>
    void FitColumns()
    {
        const double scrollBarAndMargins = 24;
        var others = Columns.Columns.Where(c => c != NameColumn).Sum(c => c.Width);
        NameColumn.Width = Math.Max(180, List.ActualWidth - others - scrollBarAndMargins);
    }

    // Anche un clic nello spazio vuoto sceglie il pannello, dove il fuoco non arriverebbe.
    void OnAnyClick(object sender, MouseButtonEventArgs e) => Activated?.Invoke();

    async void OnIncludeAll(object sender, RoutedEventArgs e)
    {
        if (Pane is not { } pane) return;
        FocusList(); // il pulsante sta per sparire
        await pane.IncludeAllAsync();
    }

    static (CleanupGroup Group, string Name)[] GroupNames =>
    [
        (CleanupGroup.All, T("Tutti", "All")), (CleanupGroup.Programs, T("Programmi", "Programs")), (CleanupGroup.Copies, T("Copie", "Copies")), (CleanupGroup.Archives, T("Archivi", "Archives")),
        (CleanupGroup.Documents, T("Documenti", "Documents")), (CleanupGroup.Pictures, T("Immagini", "Pictures")), (CleanupGroup.Media, T("Video e audio", "Video and audio")), (CleanupGroup.Other, T("Altro", "Other")),
    ];

    void UpdateCleanup(Pane pane)
    {
        updatingGroups = true;
        var narrow = ActualWidth < 500; // due pannelli in una finestra piccola: con i pesi la riga ne occuperebbe sette
        CleanupBar.Visibility = pane is { IsCleaning: true, IsSearching: false } ? Visibility.Visible : Visibility.Collapsed;
        foreach (var button in CleanupGroups.Children.OfType<RadioButton>())
        {
            var group = (CleanupGroup)button.Tag;
            var name = GroupNames.First(g => g.Group == group).Name;
            var total = pane.Groups.FirstOrDefault(g => g.Group == group);
            var waiting = group == CleanupGroup.Copies && pane.IsComparing;
            button.Content = waiting ? T("Copie: confronto in corso…", "Copies: comparing…") : total is null ? name : $"{name}  {Number(total.Count)}{(narrow ? "" : " · " + total.SizeText)}";
            button.ToolTip = total?.SizeText;
            button.Visibility = group == CleanupGroup.All || total is not null || waiting ? Visibility.Visible : Visibility.Collapsed;
            button.IsChecked = group == pane.Group;
            button.IsEnabled = !waiting || group == pane.Group;
        }
        OnlyOldBox.IsChecked = pane.OnlyOld;
        updatingGroups = false;
        UpdateCleanupHint(pane);
        UpdateCount(pane);
    }

    void UpdateCleanupHint(Pane pane)
    {
        CleanupHint.Visibility = pane.Group == CleanupGroup.Copies ? Visibility.Visible : Visibility.Collapsed;
        CleanupHint.Text = pane.SelectedPaths is [var one] && pane.OriginalOf(one) is { } original
            ? T($"È identico a «{System.IO.Path.GetFileName(original)}», che resta nella cartella.", $"Identical to “{System.IO.Path.GetFileName(original)}”, which stays in the folder.")
            : T("Qui ci sono solo le copie di troppo: gli originali restano nella cartella.", "Only the extra copies are here: the originals stay in the folder.");
    }

    void OnGroupChosen(object sender, RoutedEventArgs e)
    {
        if (updatingGroups || Pane is not { } pane) return;
        Activated?.Invoke();
        pane.ShowGroup(sender is RadioButton { Tag: CleanupGroup group } ? group : pane.Group, OnlyOldBox.IsChecked == true);
        ReturnFocus();
    }

    void UpdateCount(Pane pane)
    {
        CountText.Text =
            !pane.IsSearching ? pane.IsBusy && pane.Items.Count == 0 ? T("Caricamento…", "Loading…") : pane.Total == 1 ? T("1 elemento", "1 item") : T($"{Number(pane.Total)} elementi", $"{Number(pane.Total)} items")
            : pane.Total > pane.Items.Count && !pane.IsBusy ? T($"Mostro i primi {Number(pane.Items.Count)} di {Number(pane.Total)}", $"Showing the first {Number(pane.Items.Count)} of {Number(pane.Total)}")
            : pane is { Search.Content: true, IsBusy: true, Total: 0 } ? T("Cerco nel contenuto…", "Searching file contents…")
            : (pane.Total == 1 ? T("1 risultato", "1 result") : T($"{Number(pane.Total)} risultati", $"{Number(pane.Total)} results")) + (pane is { Search.Content: true, IsBusy: true } ? T(", cerco ancora…", ", still searching…") : "");
        EmptyText.Text = pane.IsBusy || pane.Items.Count > 0 ? ""
            : !pane.IsSearching && (pane.Group != CleanupGroup.All || pane.OnlyOld) ? T("In questo gruppo non c'è più nulla.\nScegline un altro qui sopra.", "Nothing left in this group.\nChoose another one above.")
            : !pane.IsSearching ? T("Questa cartella è vuota.\nPuoi trascinare qui dei file.", "This folder is empty.\nYou can drag files here.")
            : pane is { Search.Content: true } ? T("Nessun file contiene queste parole.\nControlla come sono scritte, o cerca in un'altra cartella.", "No file contains these words.\nCheck the spelling, or search another folder.")
            : pane.SearchText == Pane.LargestFiles ? T("Nessun file da mostrare.", "No files to show.")
            : T("Nessun file o cartella con questo nome.\nProva con meno lettere", "No file or folder with this name.\nTry fewer letters") + (pane is { Search.Everywhere: false } ? T(", o cerca «Ovunque».", ", or search “Everywhere”.") : ".");
    }

    // Il fuoco può essersi spostato mentre l'elenco cambiava: in quel caso non si tocca.
    void MoveFocusToList() { if (List.IsKeyboardFocusWithin) FocusList(); }

    /// <summary>Dopo una rilettura: stesso elemento, senza scorrere e senza selezionare nulla di nuovo.</summary>
    void RestoreFocus()
    {
        if (!List.IsKeyboardFocusWithin) return;
        if (List.SelectedItem is { } item && List.ItemContainerGenerator.ContainerFromItem(item) is ListViewItem visible) List.FocusRow(visible);
        else List.Focus();
    }

    void Select(IReadOnlyList<string> paths)
    {
        var wanted = paths.ToHashSet(StringComparer.OrdinalIgnoreCase);
        var hasNew = !wanted.IsSubsetOf(shownSelection);
        shownSelection = wanted;
        if (updating) return;
        updating = true;
        List.Select([.. List.Items.Cast<Entry>().Where(entry => wanted.Contains(entry.Path))]);
        if ((!keepPosition || hasNew) && List.SelectedItem is { } item) List.ScrollIntoView(item);
        // Il pannello non deve mai ricordare una selezione diversa da quella che si vede.
        if (List.SelectedItems.Count != paths.Count && Pane is { } pane) pane.SelectedPaths = [.. List.SelectedItems.Cast<Entry>().Select(entry => entry.Path)];
        updating = false;
    }

    void OnSelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (updating || Pane is not { } pane) return;
        updating = true;
        pane.SelectedPaths = [.. List.SelectedItems.Cast<Entry>().Select(entry => entry.Path)];
        updating = false;
    }

    // Trascinamento

    public static readonly DependencyProperty IsDropTargetProperty = DependencyProperty.RegisterAttached("IsDropTarget", typeof(bool), typeof(PaneView));
    public static bool GetIsDropTarget(DependencyObject row) => (bool)row.GetValue(IsDropTargetProperty);
    public static void SetIsDropTarget(DependencyObject row, bool value) => row.SetValue(IsDropTargetProperty, value);

    ListViewItem? pressed, dropRow;
    Point pressedAt;
    ModifierKeys pressedWith;
    string? dropTarget;
    bool selectOnRelease;

    ListViewItem? RowAt(object source) => source is DependencyObject element ? (ListViewItem?)List.ContainerFromElement(element) : null;

    void OnListMouseDown(object sender, MouseButtonEventArgs e)
    {
        (pressed, pressedAt, pressedWith, selectOnRelease) = (null, e.GetPosition(List), Keyboard.Modifiers, false);
        var row = RowAt(e.OriginalSource);
        if (row is null)
        {
            // Come in Esplora file: un clic nel vuoto toglie la selezione. Intestazioni e barra di scorrimento non sono "vuoto".
            var isEmpty = e.OriginalSource is ScrollViewer or Panel || e.OriginalSource is Border { TemplatedParent: ListView or ScrollViewer };
            if (isEmpty && Keyboard.Modifiers == ModifierKeys.None) List.UnselectAll();
            return;
        }
        if (e.ChangedButton != MouseButton.Left) return;
        pressed = row;
        if (pressedWith == ModifierKeys.Control && row.DataContext is Entry entry) List.StartFrom(entry);
        if (e.ClickCount > 1 || !row.IsSelected || List.SelectedItems.Count < 2) return;
        // Premere su uno dei selezionati, anche con Ctrl per copiare, può essere l'inizio di un trascinamento di tutti: si decide al rilascio.
        selectOnRelease = e.Handled = true;
        List.FocusRow(row);
    }

    void OnListMouseMove(object sender, MouseEventArgs e)
    {
        if (pressed?.DataContext is not Entry entry || e.LeftButton != MouseButtonState.Pressed || Pane is not { } pane) return;
        var moved = e.GetPosition(List) - pressedAt;
        if (Math.Abs(moved.X) < SystemParameters.MinimumHorizontalDragDistance && Math.Abs(moved.Y) < SystemParameters.MinimumVerticalDragDistance) return;
        if (!pressed.IsSelected || pressedWith == ModifierKeys.None && !selectOnRelease) List.Choose(entry); // il mouse può aver già sfiorato la riga vicina
        (pressed, selectOnRelease, e.Handled) = (null, false, true);
        FileData.Drag(List, pane.SelectedPaths);
    }

    void OnListMouseUp(object sender, MouseButtonEventArgs e)
    {
        if (selectOnRelease && pressed?.DataContext is Entry entry)
        {
            if (pressedWith == ModifierKeys.Control) List.Toggle(entry);
            else if (pressedWith == ModifierKeys.Shift) List.SelectTo(entry);
            else List.Choose(entry);
        }
        (pressed, selectOnRelease) = (null, false);
    }

    /// <summary>Una cartella dell'elenco, o quella aperta. Tra i risultati di una ricerca solo le cartelle.</summary>
    (string? Target, ListViewItem? Row) TargetOf(DragEventArgs e) =>
        RowAt(List.InputHitTest(e.GetPosition(List)) ?? e.OriginalSource) is { DataContext: Entry { IsFolder: true } folder } row ? (folder.Path, row) : (Pane is { IsSearching: false, Folder.Length: > 0 } pane ? pane.Folder : null, null);

    void OnDragOver(object sender, DragEventArgs e)
    {
        ScrollNearEdges(e.GetPosition(List).Y); // prima: poi si guarda che cosa è arrivato sotto il mouse
        (dropTarget, var row) = TargetOf(e);
        var target = dropTarget;
        var kind = FileData.Over(e, target, out var paths);
        Mark(kind is null ? null : row, wholePane: kind is not null && row is null);
        DropHint?.Invoke(kind is null ? null : DropRules.Describe(kind.Value, paths.Count, target!));
    }

    void OnDragLeave(object sender, DragEventArgs e)
    {
        Mark(null, wholePane: false);
        DropHint?.Invoke(null);
    }

    void OnDrop(object sender, DragEventArgs e)
    {
        OnDragLeave(sender, e);
        var target = dropTarget; // quella appena scritta nella riga di aiuto: l'elenco può essere scorso sotto il mouse
        if (FileData.Over(e, target, out var paths) is { } kind)
        {
            Activated?.Invoke();
            Dropped?.Invoke(kind, paths, target!);
        }
        e.Effects = DragDropEffects.None; // sposta Scatto: chi ha dato i file non deve cancellarli
    }

    void Mark(ListViewItem? row, bool wholePane)
    {
        DropMark.Visibility = wholePane ? Visibility.Visible : Visibility.Collapsed;
        if (row == dropRow) return;
        if (dropRow is not null) SetIsDropTarget(dropRow, false);
        if (row is not null) SetIsDropTarget(row, true);
        dropRow = row;
    }

    void ScrollNearEdges(double y)
    {
        const double edge = 30;
        if (y > edge && y < List.ActualHeight - edge || VisualTreeHelper.GetChildrenCount(List) == 0) return;
        if (VisualTreeHelper.GetChild(List, 0) is not Border { Child: ScrollViewer scroll }) return;
        if (y <= edge) scroll.LineUp(); else scroll.LineDown();
        List.UpdateLayout();
    }

    long typedAt = long.MinValue / 2;
    void OnListTextInput(object sender, TextCompositionEventArgs e) => typedAt = Environment.TickCount64;

    /// <summary>Scrivendo le prime lettere di un nome l'elenco ci va: per un attimo anche lo spazio ne fa parte.</summary>
    public bool IsTypingName => Environment.TickCount64 - typedAt < 1000;

    async void OnListKeyDown(object sender, KeyEventArgs e)
    {
        if (Pane is not { } pane) return;
        var control = Keyboard.Modifiers == ModifierKeys.Control;
        var alt = Keyboard.Modifiers == ModifierKeys.Alt;
        var none = Keyboard.Modifiers == ModifierKeys.None;
        var key = e.Key == Key.System ? e.SystemKey : e.Key;
        Func<Task>? action = key switch
        {
            Key.Enter when none && List.SelectedItem is Entry entry => () => pane.ActivateAsync(entry),
            Key.Enter when control && List.SelectedItem is Entry entry => () => pane.RevealAsync(entry),
            Key.Back when none => pane.UpAsync,
            Key.Up when alt => pane.UpAsync,
            Key.Left when alt => pane.BackAsync,
            Key.Right when alt => pane.ForwardAsync,
            Key.Tab when none => () => { OtherPaneRequested?.Invoke(); return Task.CompletedTask; },
            _ => null,
        };
        if (action is null) return;
        e.Handled = true;
        await action();
    }

    async void OnDoubleClick(object sender, MouseButtonEventArgs e)
    {
        if (e.ChangedButton == MouseButton.Left && (e.OriginalSource as FrameworkElement)?.DataContext is Entry entry && Pane is { } pane)
            await pane.ActivateAsync(entry);
    }

    async void OnHeaderClick(object sender, RoutedEventArgs e)
    {
        if (e.OriginalSource is not GridViewColumnHeader { Column: { } clicked } || Pane is not { } pane) return;
        foreach (var (column, _, sort) in Headers())
            if (column == clicked) { await pane.SortByAsync(sort); return; }
    }

    /// <summary>Se è troppo lungo per la casella, conta la fine: è il nome della cartella.</summary>
    void ShowPath(string path)
    {
        PathBox.Text = path;
        PathBox.UpdateLayout();
        PathBox.ScrollToHorizontalOffset(double.MaxValue);
    }

    async void OnPathKeyDown(object sender, KeyEventArgs e)
    {
        if (Pane is not { } pane || e.Key is not (Key.Enter or Key.Escape)) return;
        e.Handled = true;
        // Se non si è aperta, il testo resta da correggere; se nel frattempo è stato chiesto altro, il fuoco non va rubato.
        if (e.Key == Key.Enter && !await pane.OpenTypedAsync(PathBox.Text)) return;
        ShowPath(pane.Folder);
        FocusList();
    }

    void OnPathLostFocus(object sender, KeyboardFocusChangedEventArgs e) => ShowPath(Pane?.Folder ?? "");

    void OnFocusWithinChanged(object sender, DependencyPropertyChangedEventArgs e)
    {
        if (e.NewValue is true) Activated?.Invoke();
    }

    async void OnBack(object sender, RoutedEventArgs e) { if (Pane is { } pane) await pane.BackAsync(); }
    async void OnForward(object sender, RoutedEventArgs e) { if (Pane is { } pane) await pane.ForwardAsync(); }
    async void OnUp(object sender, RoutedEventArgs e) { if (Pane is { } pane) await pane.UpAsync(); }
}

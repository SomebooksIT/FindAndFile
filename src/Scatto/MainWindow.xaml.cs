using System.Collections.ObjectModel;
using System.ComponentModel;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Threading;
using Scatto.Core;

namespace Scatto;

public partial class MainWindow : Window
{
    readonly EverythingClient everything = new();
    readonly NameSearch names;
    readonly ContentSearch content = new(WindowsIndex.SearchAsync, Ripgrep.SearchAsync, CloudFolders.Roots);
    readonly int[] scopes = [0, 1]; // l'ultimo ambito di ogni modalità: Nomi parte da Ovunque, Contenuto da Questa cartella
    readonly ObservableCollection<FolderTab> tabs = [];
    readonly ObservableCollection<Place> favorites = [];
    readonly DispatcherTimer saveTimer = new() { Interval = TimeSpan.FromSeconds(1) };
    readonly DispatcherTimer drivesTimer = new() { Interval = TimeSpan.FromSeconds(1) };
    FolderTab current = null!;
    Pane? watchedPane;
    bool syncingSearchBox;
    bool unsent; // testo scritto in Contenuto e non ancora cercato
    bool focusResultsWhenReady;

    readonly string sessionFile;

    internal MainWindow(string sessionFile, JobRunner runner, Dialogs? dialogs = null)
    {
        (this.sessionFile, this.runner) = (sessionFile, runner);
        this.dialogs = dialogs ?? Question.Dialogs(this);
        commands = new(runner, this.dialogs, () => tabs.SelectMany(t => new[] { t.Left, t.Right }), CloudFolders.Roots);
        InitializeComponent();
        names = new NameSearch(everything.QueryAsync);

        LeftView.Activated += () => Activate(right: false);
        RightView.Activated += () => Activate(right: true);
        LeftView.OtherPaneRequested += () => { if (current.RightVisible) RightView.FocusList(); };
        RightView.OtherPaneRequested += LeftView.FocusList;
        saveTimer.Tick += (_, _) => SaveSession();
        drivesTimer.Tick += async (_, _) => { drivesTimer.Stop(); await ShowDrivesAsync(); if (Disks is { } open) await open.RefreshAsync(); };

        var session = Session.Load(sessionFile);
        (guideSeen, checkUpdates, lastCheck) = (session.GuideSeen, session.CheckUpdates, session.LastCheck);
        foreach (var path in session.Favorites) favorites.Add(Place.Favorite(path));
        foreach (var tab in session.Tabs) AddTab(tab);
        Favorites.ItemsSource = favorites;
        Tabs.ItemsSource = tabs;
        Tabs.SelectedIndex = session.Active;
        StartCommands();

        IsVisibleChanged += (_, _) => { UpdateShown(); if (!IsVisible) Disks?.Close(); };
        StateChanged += (_, _) => UpdateShown();
        SearchBox.Focus();
        Loaded += async (_, _) => await ShowDrivesAsync();
        ContentRendered += (_, _) => RenderMark.AfterNextFrame("rendered");
    }

    public void FocusSearch()
    {
        if (!Body.IsEnabled) return; // c'è la guida davanti
        SearchBox.Focus();
        SearchBox.SelectAll();
    }

    public void SaveSession()
    {
        saveTimer.Stop();
        try
        {
            Session.Save(sessionFile, new([.. tabs.Select(t => t.State)], tabs.IndexOf(current), [.. favorites.Select(f => f.Path)], guideSeen, checkUpdates, lastCheck));
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            ShowStatus(T("Non riesco a salvare schede e preferiti.", "Tabs and favorites could not be saved."));
        }
    }

    /// <summary>All'uscita: una scansione in corso non deve sopravvivere all'app.</summary>
    public void StopSearches()
    {
        saveTimer.Stop();
        foreach (var tab in tabs) tab.Dispose();
    }

    // Schede

    FolderTab AddTab(TabState state)
    {
        var tab = new FolderTab(state, names, content, everything.FolderSizesAsync);
        tab.PropertyChanged += (_, _) => saveTimer.Start();
        foreach (var pane in new[] { tab.Left, tab.Right })
            pane.PropertyChanged += (_, e) =>
            {
                if (tab == current && e.PropertyName is nameof(Pane.Folder) or nameof(Pane.SelectedPaths) or nameof(Pane.IsSearching) or nameof(Pane.IsCleaning)) UpdateCommands();
                else if (tab == current && e.PropertyName == nameof(Pane.Items)) ShowPreview(); // il file può essere cambiato
            };
        tabs.Add(tab);
        return tab;
    }

    void CloseTab(FolderTab tab)
    {
        if (tabs.Count == 1) AddTab(new(Session.Home, Session.Home, true, false));
        var index = tabs.IndexOf(tab);
        if (tab == current) Tabs.SelectedIndex = index + 1 < tabs.Count ? index + 1 : index - 1;
        tabs.Remove(tab);
        tab.Dispose();
        saveTimer.Start();
    }

    async void OnTabSelected(object sender, SelectionChangedEventArgs e)
    {
        if (Tabs.SelectedItem is not FolderTab tab || tab == current) return;
        current = tab;
        var rightActive = tab.RightActive;
        var focusInPane = LeftView.IsKeyboardFocusWithin || RightView.IsKeyboardFocusWithin;
        LeftView.DataContext = tab.Left;
        RightView.DataContext = tab.Right;
        ShowRight(tab.RightVisible);
        Activate(rightActive);
        UpdateShown();
        if (focusInPane) ActiveView.FocusList(); // altrimenti i tasti agirebbero sull'altro pannello
        saveTimer.Start();
        await tab.LoadAsync();
    }

    void OnNewTab(object sender, RoutedEventArgs e) => Tabs.SelectedItem = AddTab(current.State);
    void OnCloseTab(object sender, RoutedEventArgs e) => CloseTab((FolderTab)((FrameworkElement)sender).DataContext);

    void OnTabsMouseUp(object sender, MouseButtonEventArgs e)
    {
        if (e.ChangedButton == MouseButton.Middle && (e.OriginalSource as FrameworkElement)?.DataContext is FolderTab tab) CloseTab(tab);
    }

    // Pannelli

    PaneView ActiveView => current.RightActive ? RightView : LeftView;

    internal void Activate(bool right)
    {
        if (current.RightActive != right) current.RightActive = right;
        LeftView.IsActive = !right;
        RightView.IsActive = right;
        (right ? RightChoice : LeftChoice).IsChecked = true;
        UpdateCommands();
        if (watchedPane == current.ActivePane) return;
        if (watchedPane is not null) watchedPane.PropertyChanged -= OnActivePaneChanged;
        watchedPane = current.ActivePane;
        watchedPane.PropertyChanged += OnActivePaneChanged;
        SyncSearchBox();
    }

    /// <summary>Scelto accanto alla casella: il testo scritto vale per quel pannello, se non ha già una sua ricerca.</summary>
    void OnPaneChosen(object sender, RoutedEventArgs e)
    {
        var text = SearchBox.Text;
        Activate(right: sender == RightChoice);
        if (current.ActivePane.Search is null) SearchBox.Text = text;
        SearchBox.Focus();
        SearchBox.CaretIndex = SearchBox.Text.Length;
    }

    void ShowRight(bool show)
    {
        PaneChoice.Visibility = RightView.Visibility = show ? Visibility.Visible : Visibility.Collapsed;
        RightWidth.Width = show ? new GridLength(1, GridUnitType.Star) : new GridLength(0);
    }

    internal async void ToggleRight()
    {
        current.RightVisible = !current.RightVisible;
        ShowRight(current.RightVisible);
        UpdateShown();
        UpdateCommands();
        if (current.RightVisible) await current.LoadAsync();
        else if (current.RightActive)
        {
            Activate(right: false);
            LeftView.FocusList();
        }
    }

    void UpdateShown()
    {
        var windowShown = IsVisible && WindowState != WindowState.Minimized;
        foreach (var tab in tabs) tab.SetShown(windowShown && tab == current);
    }

    // Ricerca

    /// <summary>La casella è una sola: mostra sempre la ricerca del pannello attivo.</summary>
    void SyncSearchBox()
    {
        var shown = current.ActivePane.Search;
        if (shown is null && unsent) return;
        unsent = false;
        syncingSearchBox = true;
        if (shown is not null)
        {
            (shown.Content ? ContentMode : NamesMode).IsChecked = true;
            Scope.SelectedIndex = scopes[Mode] = shown.Everywhere ? 0 : 1;
        }
        if (SearchBox.Text != current.ActivePane.SearchText) SearchBox.Text = current.ActivePane.SearchText;
        syncingSearchBox = false;
        UpdateHints();
    }

    int Mode => ContentMode.IsChecked == true ? 1 : 0;

    void UpdateHints()
    {
        SearchHint.Text = Mode == 1 ? T("Cerca nel contenuto (Invio per cercare)", "Search inside files (Enter to search)") : T("Cerca per nome (Ctrl+F)", "Search by name (Ctrl+F)");
        SendButton.Visibility = unsent ? Visibility.Visible : Visibility.Collapsed;
    }

    Task StartSearchAsync()
    {
        unsent = false;
        UpdateHints();
        Bench.Mark("key");
        var (pane, everywhere) = (current.ActivePane, Scope.SelectedIndex == 0);
        return Mode == 1 ? pane.SearchContentAsync(SearchBox.Text, everywhere) : pane.SearchAsync(SearchBox.Text, everywhere);
    }

    /// <summary>I nomi si cercano subito; il contenuto aspetta Invio.</summary>
    async Task TextOrModeChangedAsync()
    {
        focusResultsWhenReady = false;
        unsent = Mode == 1 && SearchBox.Text.Trim().Length > 0;
        UpdateHints();
        if (!unsent) await StartSearchAsync();
    }

    async void OnModeChanged(object sender, RoutedEventArgs e)
    {
        if (syncingSearchBox || current is null) return;
        syncingSearchBox = true;
        Scope.SelectedIndex = scopes[Mode];
        syncingSearchBox = false;
        await TextOrModeChangedAsync();
    }

    async void OnSend(object sender, RoutedEventArgs e)
    {
        SearchBox.Focus(); // il pulsante sta per sparire
        await StartSearchAsync();
    }

    async void OnLargest(object sender, RoutedEventArgs e)
    {
        focusResultsWhenReady = false;
        var search = current.ActivePane.FindLargestAsync();
        SyncSearchBox();
        SearchBox.Focus();
        await search;
    }

    void OnModeClick(object sender, RoutedEventArgs e) => SearchBox.Focus();

    void OnActivePaneChanged(object? sender, PropertyChangedEventArgs e)
    {
        var pane = (Pane)sender!;
        if (e.PropertyName == nameof(Pane.IsSearching) && !pane.IsSearching && pane.SearchText.Length == 0) SyncSearchBox();
        if (e.PropertyName == nameof(Pane.IsBusy) && pane is { IsBusy: false, IsSearching: true, Search.Content: true }) RenderMark.AfterNextFrame("finished");
        if (e.PropertyName != nameof(Pane.Items) || !pane.IsSearching || pane is { Search.Content: true, Items.Count: 0 }) return;
        RenderMark.AfterNextFrame("results");
        if (!focusResultsWhenReady) return;
        focusResultsWhenReady = false;
        Dispatcher.BeginInvoke(ActiveView.FocusList, DispatcherPriority.Input);
    }

    async void OnSearchTextChanged(object sender, TextChangedEventArgs e)
    {
        if (syncingSearchBox || current is null) return;
        await TextOrModeChangedAsync();
    }

    async void OnScopeChanged(object sender, SelectionChangedEventArgs e)
    {
        if (syncingSearchBox || current is null) return;
        scopes[Mode] = Scope.SelectedIndex;
        if (SearchBox.Text.Length > 0 && !unsent) await StartSearchAsync();
    }

    async void OnSearchKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Tab && Keyboard.Modifiers == ModifierKeys.None)
        {
            e.Handled = true;
            (Mode == 1 ? NamesMode : ContentMode).IsChecked = true;
            return;
        }
        if (e.Key is not (Key.Down or Key.Enter)) return;
        e.Handled = true;
        if (Mode == 1)
        {
            // Il fuoco resta nella casella finché arrivano i risultati: un secondo Invio ci va.
            if (e.Key == Key.Enter && unsent) await StartSearchAsync();
            else if (current.ActivePane.Items.Count > 0) ActiveView.FocusList();
            return;
        }
        // Con i risultati vecchi ancora a schermo, un secondo Invio aprirebbe il file sbagliato.
        focusResultsWhenReady = SearchBox.Text.Trim().Length > 0 && !current.ActivePane.HasCurrentResults;
        if (!focusResultsWhenReady) ActiveView.FocusList();
    }

    // Barra laterale

    async Task ShowDrivesAsync() => Drives.ItemsSource = await Place.DrivesAsync();

    async void OnPlaceClick(object sender, RoutedEventArgs e) => await OpenPlaceAsync((string)((FrameworkElement)sender).Tag);

    async Task OpenPlaceAsync(string path)
    {
        var view = ActiveView;
        if (await current.ActivePane.OpenAsync(path)) view.FocusList();
    }

    internal DisksWindow? Disks { get; private set; }

    /// <summary>Se è già aperta la porta davanti e rilegge.</summary>
    async void OnDisks(object sender, RoutedEventArgs e)
    {
        if (Disks is { } open)
        {
            if (open.WindowState == WindowState.Minimized) open.WindowState = WindowState.Normal;
            open.Activate();
            await open.RefreshAsync();
            return;
        }
        Disks = new(async path => await OpenFromDisksAsync(path), everything.FolderSizesAsync) { Owner = this, WindowStartupLocation = WindowStartupLocation.CenterOwner };
        Disks.Closed += (_, _) => Disks = null;
        Disks.Show();
        Disks.Owner = null; // serviva a metterla al centro: con un proprietario coprirebbe sempre la cartella appena aperta
    }

    internal async Task OpenFromDisksAsync(string path)
    {
        if (WindowState == WindowState.Minimized) WindowState = WindowState.Normal;
        Activate();
        await OpenPlaceAsync(path);
    }

    void ToggleFavorite(string folder)
    {
        if (folder.Length == 0) return;
        if (favorites.FirstOrDefault(f => f.Path.Equals(folder, StringComparison.OrdinalIgnoreCase)) is { } known) favorites.Remove(known);
        else favorites.Add(Place.Favorite(folder));
        saveTimer.Start();
    }

    protected override void OnSourceInitialized(EventArgs e)
    {
        base.OnSourceInitialized(e);
        HwndSource.FromHwnd(new WindowInteropHelper(this).Handle)!.AddHook((IntPtr _, int message, IntPtr _, IntPtr _, ref bool _) =>
        {
            const int deviceChange = 0x219;
            if (message == deviceChange) { drivesTimer.Stop(); drivesTimer.Start(); } // arrivano a raffica: si aspetta l'ultimo
            return IntPtr.Zero;
        });
    }

    async void OnKeyDown(object sender, KeyEventArgs e)
    {
        if (!Body.IsEnabled) return; // c'è la guida davanti
        if (HandleFileKey(e.Key, Keyboard.Modifiers, e.IsRepeat))
        {
            e.Handled = true;
            return;
        }
        if (e.Key == Key.Escape && Keyboard.Modifiers == ModifierKeys.None && (current.ActivePane.SearchText.Length > 0 || unsent)
            && Keyboard.FocusedElement is not TextBox { Name: "PathBox" })
        {
            e.Handled = true;
            unsent = false;
            await current.ActivePane.EndSearchAsync();
            SyncSearchBox();
            ActiveView.FocusList();
            return;
        }
        if (Keyboard.Modifiers != ModifierKeys.Control) return;
        Action? action = e.Key switch
        {
            Key.F => FocusSearch,
            Key.L => ActiveView.EditPath,
            Key.P => ToggleRight,
            Key.D => () => ToggleFavorite(current.ActivePane.Folder),
            Key.R => async () => await current.ActivePane.RefreshAsync(),
            Key.T => () => Tabs.SelectedItem = AddTab(current.State),
            Key.W => () => CloseTab(current),
            Key.Tab => () => Tabs.SelectedIndex = (Tabs.SelectedIndex + 1) % tabs.Count,
            _ => null,
        };
        if (action is null) return;
        e.Handled = true;
        action();
    }
}

using System.ComponentModel;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using Scatto.Core;

namespace Scatto;

/// <summary>Un disco nell'elenco. Spazio e salute arrivano dopo il nome.</summary>
sealed class DiskRow(Place place) : INotifyPropertyChanged
{
    DiskSpace? space;
    bool read;
    DiskHealth? health;

    public event PropertyChangedEventHandler? PropertyChanged;

    public string Path => place.Path;
    public string Name => place.Name;
    public string Glyph => place.Glyph;

    public bool HasSpace => space is not null;
    public double UsedPercent => space?.UsedPercent ?? 0;
    public bool AlmostFull => space?.AlmostFull == true;
    public string SpaceText => space?.Describe() ?? (read ? T("Non risponde: forse è scollegato.", "Not responding: it may be disconnected.") : T("Leggo lo spazio…", "Reading the space…"));
    public bool IsAtRisk => health?.IsAtRisk == true;
    public string HealthText => health?.Describe() ?? "";
    public string Spoken => string.Join(". ", new[] { Name, SpaceText, AlmostFull ? T("Quasi pieno", "Almost full") : "", HealthText }.Where(t => t.Length > 0));

    public void Show(DiskSpace? found) { (space, read) = (found, true); PropertyChanged?.Invoke(this, new("")); }
    public void Show(DiskHealth found) { health = found; PropertyChanged?.Invoke(this, new("")); }
}

/// <summary>La situazione dei dischi: quanto sono pieni, come stanno e quali cartelle li riempiono.</summary>
public partial class DisksWindow : Window
{
    const int MaxFolders = 12;

    readonly Action<string> open;
    readonly WeighFolders weigh;
    CancellationTokenSource? weighing;

    // I test mettono qui dischi inventati.
    internal Func<Task<Place[]>> Drives { get; init; } = Place.DrivesAsync;
    internal Func<string, DiskSpace?> Space { get; init; } = DiskSpace.Read;
    internal Func<IReadOnlyDictionary<char, DiskHealth>> Health { get; init; } = DiskHealth.ReadAll;
    internal Func<string, long> LooseFiles { get; init; } = Disks.LooseFiles;
    internal string? SystemRoot { get; init; } = Path.GetPathRoot(Environment.SystemDirectory);

    /// <param name="open">Apre una cartella nella finestra principale.</param>
    internal DisksWindow(Action<string> open, WeighFolders weigh)
    {
        (this.open, this.weigh) = (open, weigh);
        InitializeComponent();
        Loaded += async (_, _) => await RefreshAsync();
        Closed += (_, _) => weighing?.Cancel();
    }

    /// <summary>Finisce quando i dischi sono in elenco: spazio, salute e cartelle arrivano dopo, ognuno per conto suo.</summary>
    internal async Task RefreshAsync()
    {
        var places = await Drives();
        var chosen = (DiskList.SelectedItem as DiskRow)?.Path;
        var rows = places.Select(p => new DiskRow(p)).ToArray();
        DiskList.ItemsSource = rows;
        DiskList.SelectedItem = rows.FirstOrDefault(r => r.Path == chosen) ?? rows.FirstOrDefault(r => r.Path == SystemRoot) ?? rows.FirstOrDefault();
        foreach (var row in rows) _ = ReadSpaceAsync(row);
        _ = ReadHealthAsync(rows);
    }

    async Task ReadSpaceAsync(DiskRow row) => row.Show(await Task.Run(() => Space(row.Path)));

    async Task ReadHealthAsync(DiskRow[] rows)
    {
        var known = await Task.Run(Health);
        foreach (var row in rows) if (known.TryGetValue(row.Path[0], out var health)) row.Show(health);
    }

    async void OnDiskSelected(object sender, SelectionChangedEventArgs e)
    {
        weighing?.Cancel();
        weighing = null;
        Folders.ItemsSource = null;
        Weighing.Visibility = Visibility.Collapsed;
        FoldersTitle.Text = FoldersNote.Text = "";
        if (DiskList.SelectedItem is not DiskRow disk) return;

        var mine = weighing = new();
        FoldersTitle.Text = T($"Che cosa occupa spazio in {disk.Name}", $"What is taking up space on {disk.Name}");
        FoldersNote.Text = T("Peso le cartelle: ci vuole qualche secondo.", "Weighing the folders: this takes a few seconds.");
        Weighing.Visibility = Visibility.Visible;
        IReadOnlyList<FolderBar> bars = [];
        try
        {
            var sizes = await weigh(disk.Path, mine.Token);
            if (sizes.Count > 0) bars = Disks.Heaviest(disk.Path, sizes, await Task.Run(() => LooseFiles(disk.Path)), MaxFolders);
        }
        catch (OperationCanceledException) { return; }
        catch (Exception error) when (error is IOException or InvalidDataException) { } // come senza risposta
        if (mine != weighing) return;
        Weighing.Visibility = Visibility.Collapsed;
        Folders.ItemsSource = bars;
        FoldersNote.Text = bars.Count > 0
            ? T("Fai clic su una cartella per aprirla. I pesi sono indicativi: Windows può contare lo stesso file più volte, quindi la somma può superare lo spazio occupato.",
                "Click a folder to open it. Sizes are approximate: Windows may count the same file more than once, so the total can exceed the space used.")
            : T("Qui non posso pesare le cartelle: Everything non è aperto, oppure non tiene d'occhio questo disco.", "The folders here cannot be weighed: Everything is not running, or does not watch this drive.");
    }

    void OnFolderClick(object sender, RoutedEventArgs e)
    {
        if (((FrameworkElement)sender).DataContext is FolderBar { Path: { } path }) open(path);
    }

    async void OnRefresh(object sender, RoutedEventArgs e) => await RefreshAsync();

    async void OnKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key is not (Key.F5 or Key.Escape)) return;
        e.Handled = true;
        if (e.Key == Key.Escape) Close();
        else await RefreshAsync();
    }
}

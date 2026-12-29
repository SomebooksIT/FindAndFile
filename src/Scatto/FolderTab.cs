using System.ComponentModel;
using System.IO;
using Scatto.Core;

namespace Scatto;

/// <summary>Una scheda: la coppia di pannelli. Legge dal disco solo quando serve mostrarla.</summary>
sealed class FolderTab : INotifyPropertyChanged, IDisposable
{
    readonly string leftStart, rightStart;

    public FolderTab(TabState state, NameSearch names, ContentSearch content, WeighFolders weigh)
    {
        (leftStart, rightStart, RightVisible, RightActive) = (state.Left, state.Right, state.RightVisible, state.RightActive && state.RightVisible);
        Left = new Pane(names, FolderReader.ExplorerShowsHidden, content: content, weigh: weigh);
        Right = new Pane(names, FolderReader.ExplorerShowsHidden, content: content, weigh: weigh);
        foreach (var pane in new[] { Left, Right })
            pane.PropertyChanged += (_, e) => { if (e.PropertyName == nameof(Pane.Folder)) Changed(); };
    }

    public event PropertyChangedEventHandler? PropertyChanged;

    public Pane Left { get; }
    public Pane Right { get; }
    public bool RightVisible { get; set { field = value; Changed(); } }
    public bool RightActive { get; set { field = value; Changed(); } }
    public Pane ActivePane => RightActive ? Right : Left;

    public TabState State => new(LeftFolder, RightFolder, RightVisible, RightActive);
    string LeftFolder => Left.Folder.Length > 0 ? Left.Folder : leftStart;
    string RightFolder => Right.Folder.Length > 0 ? Right.Folder : rightStart;

    public string Title
    {
        get
        {
            var folder = RightActive ? RightFolder : LeftFolder;
            return Path.GetFileName(folder) is { Length: > 0 } name ? name : folder;
        }
    }

    public Task LoadAsync() => Task.WhenAll(
        Restore(Left, leftStart), RightVisible ? Restore(Right, rightStart) : Task.CompletedTask);

    /// <summary>Solo i pannelli davvero visibili osservano le proprie cartelle.</summary>
    public void SetShown(bool shown)
    {
        Left.IsShown = shown;
        Right.IsShown = shown && RightVisible;
    }

    static Task Restore(Pane pane, string start) => pane.Folder.Length > 0 || pane.IsBusy ? Task.CompletedTask : pane.RestoreAsync(start);

    void Changed() => PropertyChanged?.Invoke(this, new(nameof(Title)));

    public void Dispose()
    {
        Left.Dispose();
        Right.Dispose();
    }
}

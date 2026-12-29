using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Scatto.Core;

namespace Scatto;

/// <summary>La colonna che mostra il contenuto del file selezionato. Non prende mai il fuoco.</summary>
public partial class PreviewView : UserControl
{
    CancellationTokenSource? loading;
    (Entry? Entry, int Selected)? shown;

    public PreviewView() => InitializeComponent();

    /// <summary>Come leggere un file; i test lo sostituiscono.</summary>
    internal Func<string, CancellationToken, Task<object>> Load { get; init; } = Preview.LoadAsync;

    /// <param name="entry">Null se non è selezionato un solo elemento.</param>
    public async void Show(Entry? entry, int selected)
    {
        if (shown == (entry, selected)) return;
        shown = (entry, selected);
        loading?.Cancel();
        var mine = loading = new();

        TitleText.Text = entry?.Name ?? T("Anteprima", "Preview");
        TitleText.ToolTip = entry?.Path;
        TypeText.Text = "";
        ShellTypes.SetEntry(TypeText, entry);
        DetailsText.Text = entry is null ? "" : string.Join("  ·  ", new[] { entry.SizeText, entry.DateText(DateTime.Now) }.Where(t => t.Length > 0));
        if (entry is null or { IsFolder: true })
        {
            Present(entry is not null ? T("È una cartella: aprila per vedere che cosa contiene.", "It is a folder: open it to see what it contains.")
                : selected > 1 ? T($"{Number(selected)} elementi selezionati.\nSelezionane uno solo per vederlo qui.", $"{Number(selected)} items selected.\nSelect just one to see it here.") : T("Seleziona un file per vederlo qui.", "Select a file to see it here."));
            return;
        }
        try
        {
            await Task.Delay(60, mine.Token); // con una freccia tenuta premuta si legge solo l'ultimo
            var load = Load(entry.Path, mine.Token);
            if (await Task.WhenAny(load, Task.Delay(200, mine.Token)) != load && !mine.IsCancellationRequested) Present(T("Carico…", "Loading…"));
            var content = await load;
            if (!mine.IsCancellationRequested) Present(content);
        }
        catch (OperationCanceledException) { }
    }

    void Present(object content)
    {
        var (text, picture, pdf) = (content as ReadText, content as ImageSource, content as PdfPages);
        ReasonText.Text = content as string ?? "";
        TextContent.Text = text?.Text ?? "";
        PictureContent.Source = picture;
        PagesContent.ItemsSource = pdf?.Pages;
        CutText.Visibility = Shown(text is { Cut: true });
        TextContent.Visibility = Shown(text is not null);
        PictureContent.Visibility = Shown(picture is not null);
        PagesContent.Visibility = Shown(pdf is not null);
        Scroller?.ScrollToTop();

        static Visibility Shown(bool yes) => yes ? Visibility.Visible : Visibility.Collapsed;
    }

    /// <summary>Una schermata più giù, o più su.</summary>
    public void ScrollPage(bool down)
    {
        if (down) Scroller?.PageDown();
        else Scroller?.PageUp();
    }

    ScrollViewer? Scroller => TextContent.IsVisible ? Find(TextContent) : PagesContent.IsVisible ? Find(PagesContent) : null;

    static ScrollViewer? Find(DependencyObject root)
    {
        if (root is ScrollViewer found) return found;
        for (var i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++)
            if (Find(VisualTreeHelper.GetChild(root, i)) is { } inside) return inside;
        return null;
    }
}

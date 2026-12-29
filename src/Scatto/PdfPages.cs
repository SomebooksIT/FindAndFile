using System.ComponentModel;
using System.IO;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Windows.Data.Pdf;
using Windows.Storage.Streams;

namespace Scatto;

/// <summary>Un PDF letto con il lettore di Windows. Le pagine si disegnano quando servono e si dimenticano quando non si vedono più.</summary>
sealed class PdfPages
{
    // Più di quante se ne vedano insieme: scorrendo in fretta, quelle già passate non si disegnano.
    const int MaxWaiting = 20;

    readonly PdfDocument document;
    readonly List<PdfPage> waiting = [];
    bool drawing;

    PdfPages(PdfDocument document)
    {
        this.document = document;
        Pages = [.. Enumerable.Range(0, (int)document.PageCount).Select(i => new PdfPage(this, document, (uint)i))];
    }

    public IReadOnlyList<PdfPage> Pages { get; }

    public static async Task<PdfPages> OpenAsync(MemoryStream content) => new(await PdfDocument.LoadFromStreamAsync(content.AsRandomAccessStream()));

    /// <summary>Va chiamato dal thread della finestra, come tutto ciò che riguarda le pagine.</summary>
    internal async void Draw(PdfPage page)
    {
        waiting.Add(page);
        if (waiting.Count > MaxWaiting)
        {
            waiting[0].Forget();
            waiting.RemoveAt(0);
        }
        if (drawing) return;
        drawing = true;
        while (waiting.Count > 0)
        {
            var last = waiting[^1]; // l'ultima chiesta è quella che si sta guardando
            waiting.RemoveAt(waiting.Count - 1);
            last.Show(await Task.Run(() => DrawAsync(last.Index)));
        }
        drawing = false;
    }

    async Task<ImageSource?> DrawAsync(uint index)
    {
        try
        {
            using var page = document.GetPage(index);
            using var drawn = new InMemoryRandomAccessStream();
            // Larga 1200, ma con un limite: una pagina strettissima e lunghissima occuperebbe tutta la memoria del PC.
            const double width = 1200, pixels = 12_000_000, side = 16_000;
            var (w, h) = (page.Size.Width, page.Size.Height);
            var scale = Math.Min(width / w, Math.Min(Math.Sqrt(pixels / (w * h)), side / h));
            await page.RenderToStreamAsync(drawn, new PdfPageRenderOptions { DestinationWidth = (uint)Math.Max(1, w * scale), DestinationHeight = (uint)Math.Max(1, h * scale) });
            var image = new BitmapImage();
            image.BeginInit();
            image.CacheOption = BitmapCacheOption.OnLoad;
            image.StreamSource = drawn.AsStreamForRead();
            image.EndInit();
            image.Freeze();
            return image;
        }
        catch (Exception) { return null; } // una pagina danneggiata resta bianca, le altre si vedono
    }
}

sealed class PdfPage(PdfPages owner, PdfDocument document, uint index) : INotifyPropertyChanged
{
    readonly Lazy<Windows.Foundation.Size> size = new(() =>
    {
        try { using var page = document.GetPage(index); return page.Size; }
        catch (Exception) { return new(210, 297); }
    });
    readonly WeakReference<ImageSource?> image = new(null); // 8 MB a pagina: la tiene viva solo chi la mostra
    bool asked;

    public event PropertyChangedEventHandler? PropertyChanged;

    public uint Index => index;
    public double Width => size.Value.Width;
    public double Height => size.Value.Height;

    public ImageSource? Image
    {
        get
        {
            if (image.TryGetTarget(out var known)) return known;
            if (!asked)
            {
                asked = true;
                owner.Draw(this);
            }
            return null;
        }
    }

    internal void Forget() => asked = false;

    internal void Show(ImageSource? drawn)
    {
        if (drawn is null) return; // resta "chiesta": riprovare darebbe lo stesso esito
        image.SetTarget(drawn);
        asked = false;
        PropertyChanged?.Invoke(this, new(nameof(Image)));
        GC.KeepAlive(drawn);
    }
}

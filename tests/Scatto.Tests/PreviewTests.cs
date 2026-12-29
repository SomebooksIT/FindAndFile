using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Scatto.Core;
using static Scatto.Tests.TestUi;

namespace Scatto.Tests;

/// <summary>Che cosa l'anteprima mostra di ogni file, e che cosa dice quando non può.</summary>
[TestClass, DoNotParallelize]
public class PreviewTests
{
    readonly TempFolder temp = new();
    [TestCleanup] public void Cleanup() => temp.Dispose();

    static Task<object> Load(string path) => Preview.LoadAsync(path, default);

    static byte[] Pdf(int pages, string size = "200 300")
    {
        var (text, offsets) = (new StringBuilder("%PDF-1.4\n"), new List<int>());
        void Object(string body) { offsets.Add(text.Length); text.Append($"{offsets.Count} 0 obj\n{body}\nendobj\n"); }
        Object("<</Type/Catalog/Pages 2 0 R>>");
        Object($"<</Type/Pages/Count {pages}/Kids[{string.Join(' ', Enumerable.Range(0, pages).Select(i => $"{3 + i * 2} 0 R"))}]>>");
        for (var i = 0; i < pages; i++)
        {
            Object($"<</Type/Page/Parent 2 0 R/MediaBox[0 0 {size}]/Contents {4 + i * 2} 0 R>>");
            Object("<</Length 26>>\nstream\n1 0 0 rg 0 0 200 300 re f \nendstream");
        }
        var xref = text.Length;
        text.Append($"xref\n0 {offsets.Count + 1}\n0000000000 65535 f \n");
        foreach (var offset in offsets) text.Append($"{offset:0000000000} 00000 n \n");
        text.Append($"trailer<</Size {offsets.Count + 1}/Root 1 0 R>>\nstartxref\n{xref}\n%%EOF");
        return Encoding.ASCII.GetBytes(text.ToString());
    }

    string Picture(string name, BitmapEncoder encoder, ushort? orientation = null)
    {
        var metadata = orientation is null ? null : new BitmapMetadata("jpg");
        metadata?.SetQuery("/app1/ifd/{ushort=274}", orientation!.Value);
        encoder.Frames.Add(BitmapFrame.Create(BitmapSource.Create(40, 20, 96, 96, PixelFormats.Bgr24, null, new byte[40 * 3 * 20], 120), null, metadata, null));
        var path = Path.Combine(temp.Path, name);
        using var file = File.Create(path);
        encoder.Save(file);
        return path;
    }

    [TestMethod]
    public async Task TextIsShown() => Assert.AreEqual(new ReadText("ciao", false), await Load(temp.Text("a.txt", "ciao")));

    [TestMethod]
    public async Task PdfPagesAreDrawn()
    {
        var path = temp.File("a.pdf");
        File.WriteAllBytes(path, Pdf(3));
        var pdf = (PdfPages)await Load(path);

        Assert.HasCount(3, pdf.Pages);
        Assert.AreEqual(1.5, pdf.Pages[0].Height / pdf.Pages[0].Width, 0.01);
        await Ui.InvokeAsync(async () =>
        {
            _ = pdf.Pages[2].Image; // chiederla la fa disegnare
            ImageSource? drawn = null;
            pdf.Pages[2].PropertyChanged += (_, _) => drawn = pdf.Pages[2].Image;
            for (var i = 0; i < 300 && drawn is null; i++) await Task.Delay(10);
            var pixel = new byte[4];
            new FormatConvertedBitmap((BitmapSource)drawn!, PixelFormats.Bgra32, null, 0).CopyPixels(new Int32Rect(5, 5, 1, 1), pixel, 4, 0);
            CollectionAssert.AreEqual(new byte[] { 0, 0, 255, 255 }, pixel);
        }).Task.Unwrap();
    }

    /// <summary>Una pagina strettissima e lunghissima, ingrandita alla larghezza solita, occuperebbe tutta la memoria del PC.</summary>
    [TestMethod]
    [DataRow("200 3000")]
    [DataRow("3000 20")]
    public async Task AnOddPageStaysSmall(string size)
    {
        var path = temp.File("a.pdf");
        File.WriteAllBytes(path, Pdf(1, size));
        var page = ((PdfPages)await Load(path)).Pages[0];
        await Ui.InvokeAsync(async () =>
        {
            BitmapSource? drawn = null;
            page.PropertyChanged += (_, _) => drawn = (BitmapSource?)page.Image;
            _ = page.Image;
            for (var i = 0; i < 300 && drawn is null; i++) await Task.Delay(10);
            Assert.IsNotNull(drawn);
            Assert.IsLessThanOrEqualTo(12_100_000, drawn.PixelWidth * drawn.PixelHeight);
            Assert.AreEqual(page.Height / page.Width, (double)drawn.PixelHeight / drawn.PixelWidth, page.Height / page.Width * 0.1);
        }).Task.Unwrap();
    }

    /// <summary>Quelle ancora sullo schermo non chiedono una seconda volta: scartarle le lascerebbe bianche.</summary>
    [TestMethod]
    public async Task ManyPagesInSightAreAllDrawn()
    {
        var path = temp.File("a.pdf");
        File.WriteAllBytes(path, Pdf(12));
        var pdf = (PdfPages)await Load(path);
        await Ui.InvokeAsync(async () =>
        {
            var drawn = new Dictionary<PdfPage, ImageSource?>();
            foreach (var page in pdf.Pages)
            {
                page.PropertyChanged += (_, _) => drawn[page] = page.Image;
                _ = page.Image;
            }
            for (var i = 0; i < 300 && drawn.Count < 12; i++) await Task.Delay(10);
            Assert.HasCount(12, drawn);
        }).Task.Unwrap();
    }

    [TestMethod]
    public async Task PicturesAreShown()
    {
        var picture = (BitmapSource)await Load(Picture("a.png", new PngBitmapEncoder()));
        Assert.AreEqual((40, 20), (picture.PixelWidth, picture.PixelHeight));
    }

    /// <summary>I telefoni salvano la foto girata e annotano di quanto.</summary>
    [TestMethod]
    public async Task PhotosStandUpright()
    {
        var picture = (BitmapSource)await Load(Picture("a.jpg", new JpegBitmapEncoder(), orientation: 6));
        Assert.AreEqual((20, 40), (picture.PixelWidth, picture.PixelHeight));
    }

    [TestMethod]
    [DataRow("a.exe", "MZ\0\0", "Di questo tipo di file non posso mostrare il contenuto.")]
    [DataRow("a.txt", "", "Il file è vuoto.")]
    [DataRow("a.txt", "  \n ", "Non contiene testo.")]
    [DataRow("a.docx", "non è un documento", "Non riesco a leggerlo: può essere danneggiato o protetto da password.")]
    [DataRow("a.pdf", "non è un documento", "Non riesco a leggerlo: può essere danneggiato o protetto da password.")]
    [DataRow("a.jpg", "non è una foto", "Non riesco a leggerlo: può essere danneggiato o protetto da password.")]
    [DataRow("a.heic", "non è una foto", "Windows non riesce a mostrarla: può mancargli il componente per questo tipo di immagine, oppure il file è danneggiato.")]
    public async Task OtherwiseItSaysWhy(string name, string content, string reason) => Assert.AreEqual(reason, await Load(temp.Text(name, content)));

    [TestMethod]
    public async Task AMissingOrBusyFileSaysSo()
    {
        Assert.AreEqual("Il file non c'è più.", await Load(Path.Combine(temp.Path, "sparito.txt")));
        var busy = temp.Text("a.txt", "ciao");
        using var locked = new FileStream(busy, FileMode.Open, FileAccess.Read, FileShare.None);
        Assert.AreEqual("Un altro programma lo sta usando.", await Load(busy));
    }

    /// <summary>Se provasse ad aprirlo, qui direbbe che un altro programma lo sta usando.</summary>
    [TestMethod]
    public async Task AnOnlineFileIsNeverOpened()
    {
        var path = temp.Text("a.txt", "ciao");
        File.SetAttributes(path, FileAttributes.Offline);
        using var locked = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.None);
        StringAssert.StartsWith((string)await Load(path), "Sta solo su OneDrive");
    }

    [TestMethod]
    public async Task NothingStaysOpen()
    {
        var pdf = temp.File("a.pdf");
        File.WriteAllBytes(pdf, Pdf(2));
        foreach (var path in new[] { pdf, Picture("a.png", new PngBitmapEncoder()), temp.Text("a.txt", "ciao") })
        {
            var shown = await Load(path);
            using (new FileStream(path, FileMode.Open, FileAccess.ReadWrite, FileShare.None)) { }
            GC.KeepAlive(shown);
        }
    }

    [TestMethod]
    public Task TheLastChosenFileWins() => Ui.InvokeAsync(async () =>
    {
        var answers = new Dictionary<string, TaskCompletionSource<object>>();
        var view = new PreviewView { Load = (path, _) => (answers[path] = new()).Task };
        static Entry Item(string name) => new(name, name, false, 1, default, FileAttributes.Normal);
        view.Show(Item("vecchio"), 1);
        await Task.Delay(150);
        view.Show(Item("nuovo"), 1);
        await Task.Delay(150);
        answers["nuovo"].SetResult(new ReadText("nuovo", false));
        answers["vecchio"].SetResult(new ReadText("vecchio", false));
        await Settle();
        Assert.AreEqual("nuovo", view.TextContent.Text);
        Assert.AreEqual("nuovo", view.TitleText.Text);
    }).Task.Unwrap();
}

using System.IO;
using System.Windows.Media.Imaging;
using Scatto.Core;

namespace Scatto;

/// <summary>Il contenuto di un file da mostrare senza aprirlo con il suo programma, e senza tenerlo occupato.</summary>
static class Preview
{
    internal const long MaxBytes = 200 << 20;

    /// <returns>Un ReadText, un PdfPages, un BitmapSource, oppure una frase che dice perché non si vede.</returns>
    public static Task<object> LoadAsync(string path, CancellationToken ct) => Task.Run(() => ReadAsync(path, ct), ct);

    static async Task<object> ReadAsync(string path, CancellationToken ct)
    {
        try
        {
            if (FolderReader.FromPath(path) is not { } file) return T("Il file non c'è più.", "The file is gone.");
            if (file.IsCloudOnly) return T("Sta solo su OneDrive: per mostrarlo dovrei scaricarlo. Se lo apri, Windows lo scarica.", "It is only on OneDrive: showing it would mean downloading it. If you open it, Windows downloads it.");
            if (new FileInfo(path).LinkTarget is not null) return T("È un collegamento a un altro file: aprilo per vederlo.", "It is a link to another file: open it to see it."); // che potrebbe stare solo su OneDrive
            switch (file.Extension.ToLowerInvariant())
            {
                case ".pdf":
                    if (file.Size > MaxBytes) return TooBig;
                    return await PdfPages.OpenAsync(await ReadAllAsync(path, ct));
                case ".jpg" or ".jpeg" or ".png" or ".gif" or ".bmp" or ".tif" or ".tiff" or ".webp" or ".heic" or ".ico":
                    if (file.Size > MaxBytes) return TooBig;
                    return Picture(await ReadAllAsync(path, ct));
                default:
                    return DocumentText.Read(path, ct) switch
                    {
                        null => T("Di questo tipo di file non posso mostrare il contenuto.", "The contents of this type of file cannot be shown."),
                        var read when !string.IsNullOrWhiteSpace(read.Text) => read,
                        _ => file.Size == 0 ? T("Il file è vuoto.", "The file is empty.") : T("Non contiene testo.", "It contains no text."),
                    };
            }
        }
        catch (OperationCanceledException) { throw; }
        // Un file scaricato può contenere qualunque cosa: qualsiasi errore vale come "non si legge", mai come un guasto dell'app.
        catch (Exception e)
        {
            const int sharing = unchecked((int)0x80070020), password = unchecked((int)0x8007052B);
            return e.HResult == sharing ? T("Un altro programma lo sta usando.", "Another program is using it.")
                : e.HResult == password ? T("È protetto da password.", "It is password-protected.")
                : e is UnauthorizedAccessException ? T("Non hai il permesso di leggerlo.", "You do not have permission to read it.")
                : Path.GetExtension(path).ToLowerInvariant() is ".heic" or ".webp" ? T("Windows non riesce a mostrarla: può mancargli il componente per questo tipo di immagine, oppure il file è danneggiato.", "Windows cannot show it: the component for this type of picture may be missing, or the file may be damaged.")
                : T("Non riesco a leggerlo: può essere danneggiato o protetto da password.", "It cannot be read: it may be damaged or password-protected.");
        }
    }

    static string TooBig => T("È troppo grande per l'anteprima.", "It is too large to preview.");

    static async Task<MemoryStream> ReadAllAsync(string path, CancellationToken ct)
    {
        using var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        var copy = new MemoryStream((int)file.Length);
        await file.CopyToAsync(copy, ct);
        copy.Position = 0;
        return copy;
    }

    static BitmapImage Picture(MemoryStream content)
    {
        const int enough = 1600;
        var frame = BitmapDecoder.Create(content, BitmapCreateOptions.DelayCreation, BitmapCacheOption.None).Frames[0];
        var (width, height, rotation) = (frame.PixelWidth, frame.PixelHeight, RotationOf(frame));
        content.Position = 0;
        var picture = new BitmapImage();
        picture.BeginInit();
        picture.CacheOption = BitmapCacheOption.OnLoad;
        picture.StreamSource = content;
        if (width >= height && width > enough) picture.DecodePixelWidth = enough;
        else if (height > enough) picture.DecodePixelHeight = enough;
        picture.Rotation = rotation;
        picture.EndInit();
        picture.Freeze();
        return picture;
    }

    static Rotation RotationOf(BitmapFrame frame)
    {
        try
        {
            return (frame.Metadata as BitmapMetadata)?.GetQuery("System.Photo.Orientation") switch
            {
                (ushort)3 => Rotation.Rotate180,
                (ushort)6 => Rotation.Rotate90,
                (ushort)8 => Rotation.Rotate270,
                _ => Rotation.Rotate0,
            };
        }
        catch (Exception e) when (e is NotSupportedException or ArgumentException or InvalidOperationException) { return Rotation.Rotate0; } // formati senza questa nota
    }
}

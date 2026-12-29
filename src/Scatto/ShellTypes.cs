using System.Collections.Concurrent;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media.Imaging;
using Scatto.Core;

namespace Scatto;

sealed record ShellType(string Name, BitmapSource? Icon);

/// <summary>Icona e nome del tipo secondo Windows, uno per estensione e senza mai aprire il file.</summary>
static class ShellTypes
{
    static readonly ConcurrentDictionary<string, Task<ShellType>> Known = new(StringComparer.OrdinalIgnoreCase);

    public static Task<ShellType> GetAsync(Entry entry) =>
        Known.GetOrAdd(entry.IsFolder ? "" : entry.Extension is { Length: > 0 } e ? e : ".", LoadLater);

    /// <summary>Riempie un Image con l'icona o un TextBlock con il tipo, appena sono pronti.</summary>
    public static readonly DependencyProperty EntryProperty = DependencyProperty.RegisterAttached(
        "Entry", typeof(Entry), typeof(ShellTypes), new PropertyMetadata(OnEntryChanged));
    public static Entry? GetEntry(DependencyObject target) => (Entry?)target.GetValue(EntryProperty);
    public static void SetEntry(DependencyObject target, Entry? value) => target.SetValue(EntryProperty, value);

    static async void OnEntryChanged(DependencyObject target, DependencyPropertyChangedEventArgs e)
    {
        if (e.NewValue is not Entry entry) return;
        var loading = GetAsync(entry);
        if (!loading.IsCompleted) Fill(target, null);
        var type = await loading;
        if (ReferenceEquals(GetEntry(target), entry)) Fill(target, type); // la riga può essere già riusata per un altro file
    }

    static void Fill(DependencyObject target, ShellType? type)
    {
        if (target is Image image) image.Source = type?.Icon;
        else if (target is TextBlock text) text.Text = type?.Name ?? "";
    }

    // Molti gestori di icone funzionano solo da un thread STA.
    static readonly BlockingCollection<(string Extension, TaskCompletionSource<ShellType> Result)> Requests = StartWorker();

    static BlockingCollection<(string, TaskCompletionSource<ShellType>)> StartWorker()
    {
        var requests = new BlockingCollection<(string Extension, TaskCompletionSource<ShellType> Result)>();
        var worker = new Thread(() =>
        {
            foreach (var (extension, result) in requests.GetConsumingEnumerable())
            {
                try { result.SetResult(Load(extension)); }
                catch (Exception) { result.SetResult(new("", null)); } // un'icona mancante non deve fermare l'app
            }
        }) { IsBackground = true, Name = "Icone" };
        worker.SetApartmentState(ApartmentState.STA);
        worker.Start();
        return requests;
    }

    static Task<ShellType> LoadLater(string extension)
    {
        var result = new TaskCompletionSource<ShellType>(TaskCreationOptions.RunContinuationsAsynchronously);
        Requests.Add((extension, result));
        return result.Task;
    }

    static ShellType Load(string extension)
    {
        const uint attributesOnly = 0x10, typeName = 0x400, icon = 0x100;
        const uint directory = 0x10, normal = 0x80;
        var info = new FileInfoData();
        SHGetFileInfo("x" + extension, extension.Length == 0 ? directory : normal, ref info, (uint)Marshal.SizeOf<FileInfoData>(), attributesOnly | typeName | icon);
        if (info.Icon == 0) return new(info.TypeName, null);
        try
        {
            var image = Imaging.CreateBitmapSourceFromHIcon(info.Icon, Int32Rect.Empty, BitmapSizeOptions.FromEmptyOptions());
            image.Freeze();
            return new(info.TypeName, image);
        }
        finally { DestroyIcon(info.Icon); }
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    struct FileInfoData
    {
        public IntPtr Icon; public int IconIndex; public uint Attributes;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 260)] public string DisplayName;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 80)] public string TypeName;
    }

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    static extern IntPtr SHGetFileInfo(string path, uint attributes, ref FileInfoData info, uint size, uint flags);
    [DllImport("user32.dll")] static extern bool DestroyIcon(IntPtr icon);
}

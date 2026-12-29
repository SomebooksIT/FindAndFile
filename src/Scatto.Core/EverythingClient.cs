using System.Buffers.Binary;
using System.Collections.Concurrent;
using System.Runtime.InteropServices;
using System.Text;

namespace Scatto.Core;

public sealed record EverythingResult(int Total, IReadOnlyList<Entry> Items);

/// <summary>Interroga Everything 1.4 con WM_COPYDATA. Le risposte arrivano a una finestra nascosta con un thread proprio.</summary>
public sealed class EverythingClient : IDisposable
{
    const string ServerClass = "EVERYTHING_TASKBAR_NOTIFICATION";
    const uint WmClose = 0x10, WmDestroy = 0x02, WmCopyData = 0x4A, WmEverything = 0x400;
    const int QueryMessage = 18, IsDatabaseLoaded = 401;
    const int RequestFields = 0x4 | 0x10 | 0x40 | 0x100; // percorso, dimensione, data di modifica, attributi
    static readonly TimeSpan ReplyTimeout = TimeSpan.FromSeconds(10);

    readonly ConcurrentDictionary<int, TaskCompletionSource<byte[]>> pending = new();
    // Everything serve una sola richiesta per finestra: una seconda annullerebbe la prima.
    readonly SemaphoreSlim oneAtATime = new(1);
    readonly WindowProc windowProc; // il campo impedisce al GC di raccogliere il delegate
    readonly IntPtr window;
    int lastId;

    public EverythingClient()
    {
        windowProc = OnMessage;
        var ready = new TaskCompletionSource<IntPtr>();
        new Thread(() => RunWindow(ready)) { IsBackground = true, Name = "Everything" }.Start();
        window = ready.Task.GetAwaiter().GetResult();
    }

    /// <summary>Restituisce null se Everything è chiuso, bloccato o sta ancora caricando l'indice.</summary>
    public async Task<EverythingResult?> QueryAsync(string query, int max, SortColumn sort, bool descending, CancellationToken ct) =>
        await AskAsync((window, id) => BuildQuery(window, id, max, SortCode(sort, descending), query), ct).ConfigureAwait(false) is { } reply ? Parse(reply) : null;

    public Task<IReadOnlyDictionary<string, long>> FolderSizesAsync(string folder, CancellationToken ct) => FolderSizes.ReadAsync(folder, (text, start, max) =>
        AskAsync((window, id) => BuildQuery(window, id, max, SortCode(SortColumn.Name, false), text, FolderSizes.Fields, start), ct));

    async Task<byte[]?> AskAsync(Func<int, int, byte[]> build, CancellationToken ct)
    {
        await oneAtATime.WaitAsync(ct).ConfigureAwait(false);
        var id = Interlocked.Increment(ref lastId);
        var reply = new TaskCompletionSource<byte[]>(TaskCreationOptions.RunContinuationsAsynchronously);
        pending[id] = reply;
        try
        {
            var request = build((int)window, id);
            if (!await Task.Run(() => Send(request), ct).ConfigureAwait(false)) return null;
            return await reply.Task.WaitAsync(ReplyTimeout, ct).ConfigureAwait(false);
        }
        catch (TimeoutException) { return null; }
        finally
        {
            pending.TryRemove(id, out _);
            oneAtATime.Release();
        }
    }

    static int SortCode(SortColumn sort, bool descending) => (descending ? 1 : 0) + sort switch
    {
        SortColumn.Size => 5,
        SortColumn.Type => 7,
        SortColumn.Modified => 13,
        _ => 1,
    };

    internal static byte[] BuildQuery(int replyWindow, int id, int max, int sort, string query, int fields = RequestFields, int start = 0)
    {
        int[] header = [replyWindow, id, 0, start, max, fields, sort];
        return [.. MemoryMarshal.AsBytes<int>(header), .. Encoding.Unicode.GetBytes(query + "\0")];
    }

    internal static EverythingResult Parse(ReadOnlySpan<byte> data)
    {
        try
        {
            var total = Int(data, 0);
            var items = new Entry[Int(data, 4)];
            for (var i = 0; i < items.Length; i++)
            {
                var flags = Int(data, 20 + i * 8);
                var item = data[Int(data, 24 + i * 8)..];
                var length = Int(item, 0) * 2;
                var path = new string(MemoryMarshal.Cast<byte, char>(item.Slice(4, length)));
                var rest = item[(4 + length + 2)..];
                var isFolder = flags != 0; // 1 = cartella, 2 = disco
                var name = Path.GetFileName(path);
                var date = BinaryPrimitives.ReadInt64LittleEndian(rest[8..]);
                items[i] = new Entry(path, name.Length == 0 ? path : name, isFolder,
                    isFolder ? -1 : BinaryPrimitives.ReadInt64LittleEndian(rest),
                    date > 0 && date < DateTime.MaxValue.ToFileTimeUtc() ? DateTime.FromFileTime(date) : default,
                    (FileAttributes)Int(rest, 16));
            }
            return new EverythingResult(total, items);
        }
        catch (Exception e) when (e is ArgumentOutOfRangeException or OverflowException)
        {
            throw new InvalidDataException("Risposta di Everything incompleta", e);
        }

        static int Int(ReadOnlySpan<byte> bytes, int offset) => BinaryPrimitives.ReadInt32LittleEndian(bytes[offset..]);
    }

    bool Send(byte[] request)
    {
        const uint abortIfHung = 2;
        var server = FindWindow(ServerClass, null);
        if (server == 0) return false;
        if (SendMessageTimeout(server, WmEverything, IsDatabaseLoaded, 0, abortIfHung, 1000, out var loaded) == 0 || loaded == 0) return false;

        var pinned = GCHandle.Alloc(request, GCHandleType.Pinned);
        try
        {
            var data = new CopyData { Message = QueryMessage, Size = request.Length, Data = pinned.AddrOfPinnedObject() };
            return SendMessageTimeout(server, WmCopyData, window, ref data, abortIfHung, 1000, out var accepted) != 0 && accepted != 0;
        }
        finally { pinned.Free(); }
    }

    void RunWindow(TaskCompletionSource<IntPtr> ready)
    {
        const int messageOnly = -3;
        var name = "Scatto.Everything." + Guid.NewGuid().ToString("N");
        var definition = new WindowClass { Procedure = windowProc, Name = name };
        RegisterClass(ref definition);
        ready.SetResult(CreateWindowEx(0, name, null, 0, 0, 0, 0, 0, messageOnly, 0, 0, 0));
        while (GetMessage(out var message, 0, 0, 0) > 0) DispatchMessage(ref message);
    }

    IntPtr OnMessage(IntPtr hwnd, uint message, IntPtr wParam, IntPtr lParam)
    {
        if (message == WmCopyData)
        {
            var data = Marshal.PtrToStructure<CopyData>(lParam);
            if (!pending.TryGetValue((int)data.Message, out var reply)) return 0;
            var copy = new byte[data.Size];
            Marshal.Copy(data.Data, copy, 0, copy.Length);
            reply.TrySetResult(copy);
            return 1;
        }
        if (message == WmDestroy) PostQuitMessage(0);
        return DefWindowProc(hwnd, message, wParam, lParam);
    }

    public void Dispose() => PostMessage(window, WmClose, 0, 0);

    delegate IntPtr WindowProc(IntPtr hwnd, uint message, IntPtr wParam, IntPtr lParam);

    [StructLayout(LayoutKind.Sequential)]
    struct CopyData { public IntPtr Message; public int Size; public IntPtr Data; }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    struct WindowClass
    {
        public uint Style; public WindowProc Procedure; public int ClassExtra, WindowExtra;
        public IntPtr Instance, Icon, Cursor, Background; public string? Menu; public string Name;
    }

    [StructLayout(LayoutKind.Sequential)]
    struct Message { public IntPtr Window; public uint Id; public IntPtr WParam, LParam; public uint Time; public int X, Y, Private; }

    [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern IntPtr FindWindow(string className, string? title);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern IntPtr SendMessageTimeout(IntPtr hwnd, uint message, IntPtr wParam, IntPtr lParam, uint flags, uint timeout, out IntPtr result);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern IntPtr SendMessageTimeout(IntPtr hwnd, uint message, IntPtr wParam, ref CopyData lParam, uint flags, uint timeout, out IntPtr result);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern ushort RegisterClass(ref WindowClass definition);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern IntPtr CreateWindowEx(uint exStyle, string className, string? title, uint style, int x, int y, int width, int height, IntPtr parent, IntPtr menu, IntPtr instance, IntPtr parameter);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern IntPtr DefWindowProc(IntPtr hwnd, uint message, IntPtr wParam, IntPtr lParam);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern int GetMessage(out Message message, IntPtr hwnd, uint first, uint last);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern IntPtr DispatchMessage(ref Message message);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern bool PostMessage(IntPtr hwnd, uint message, IntPtr wParam, IntPtr lParam);
    [DllImport("user32.dll")] static extern void PostQuitMessage(int code);
}

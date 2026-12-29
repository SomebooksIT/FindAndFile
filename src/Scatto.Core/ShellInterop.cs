using System.Runtime.InteropServices;

namespace Scatto.Core;

/// <summary>Le interfacce COM di Windows per le operazioni sui file. L'ordine dei metodi è quello del sistema: non va cambiato.</summary>
static class ShellInterop
{
    public static readonly Guid RecycleBin = new("B7534046-3ECB-4C18-BE4E-64CD4CB7D6AC");
    static readonly Guid EnumItems = new("94f60519-2850-4924-aa5a-d15e84868039");

    public const uint AmbiguousName = 0xA0270001;

    /// <summary>Windows toglie spazi e punti finali: "doc " diventerebbe "doc", cioè forse un altro file.</summary>
    public static bool IsAmbiguous(string path) => path.Split('\\').Any(part => part.EndsWith(' ') || part.EndsWith('.'));

    public static IShellItem Item(string path)
    {
        if (IsAmbiguous(path)) throw new COMException(null, unchecked((int)AmbiguousName));
        SHCreateItemFromParsingName(path, 0, typeof(IShellItem).GUID, out var item);
        return item;
    }

    /// <summary>Il percorso completo, anche per un elemento nel cestino. Oltre 260 caratteri le cartelle sono abbreviate.</summary>
    public static string PathOf(IShellItem item)
    {
        const uint desktopAbsoluteParsing = 0x80028000;
        item.GetDisplayName(desktopAbsoluteParsing, out var path);
        return path;
    }

    /// <summary>Gli elementi del cestino richiesti, presi dal cestino stesso: spostarli da lì li ripristina senza lasciare tracce.</summary>
    public static Dictionary<string, IShellItem> FindInRecycleBin(IEnumerable<string> paths)
    {
        var wanted = paths.ToHashSet(StringComparer.OrdinalIgnoreCase);
        var found = new Dictionary<string, IShellItem>(StringComparer.OrdinalIgnoreCase);
        SHGetKnownFolderItem(RecycleBin, 0, 0, typeof(IShellItem).GUID, out var bin);
        bin.BindToHandler(0, EnumItems, typeof(IEnumShellItems).GUID, out var enumerator);
        var items = (IEnumShellItems)enumerator;
        while (found.Count < wanted.Count && items.Next(1, out var item, out var count) == 0 && count == 1)
            if (PathOf(item) is var path && wanted.Contains(path)) found[path] = item;
        return found;
    }

    [DllImport("shell32.dll", CharSet = CharSet.Unicode, PreserveSig = false)]
    static extern void SHCreateItemFromParsingName(string path, nint context, in Guid type, [MarshalAs(UnmanagedType.Interface)] out IShellItem item);

    [DllImport("shell32.dll", PreserveSig = false)]
    static extern void SHGetKnownFolderItem(in Guid id, uint flags, nint token, in Guid type, [MarshalAs(UnmanagedType.Interface)] out IShellItem item);
}

[ComImport, Guid("3ad05575-8857-4850-9277-11b85bdb8e09")]
class FileOperationObject;

[ComImport, InterfaceType(ComInterfaceType.InterfaceIsIUnknown), Guid("43826d1e-e718-42ee-bc55-a1e261c37bfe")]
interface IShellItem
{
    void BindToHandler(nint context, in Guid handler, in Guid type, [MarshalAs(UnmanagedType.Interface)] out object result);
    void GetParent(out IShellItem parent);
    void GetDisplayName(uint kind, [MarshalAs(UnmanagedType.LPWStr)] out string name);
    void GetAttributes(uint mask, out uint attributes);
    void Compare(IShellItem other, uint hint, out int order);
}

[ComImport, InterfaceType(ComInterfaceType.InterfaceIsIUnknown), Guid("70629033-e363-4a28-a567-0db78006e6d7")]
interface IEnumShellItems
{
    [PreserveSig] int Next(uint count, out IShellItem item, out uint fetched);
    void Skip(uint count);
    void Reset();
    void Clone(out IEnumShellItems copy);
}

[ComImport, InterfaceType(ComInterfaceType.InterfaceIsIUnknown), Guid("947aab5f-0a5c-4c13-b4d6-4bf7836fc9f8")]
interface IFileOperation
{
    void Advise(IFileOperationProgressSink sink, out uint cookie);
    void Unadvise(uint cookie);
    void SetOperationFlags(uint flags);
    void SetProgressMessage([MarshalAs(UnmanagedType.LPWStr)] string message);
    void SetProgressDialog(nint dialog);
    void SetProperties(nint properties);
    void SetOwnerWindow(nint window);
    void ApplyPropertiesToItem(IShellItem item);
    void ApplyPropertiesToItems(nint items);
    void RenameItem(IShellItem item, [MarshalAs(UnmanagedType.LPWStr)] string name, IFileOperationProgressSink? sink);
    void RenameItems(nint items, [MarshalAs(UnmanagedType.LPWStr)] string name);
    void MoveItem(IShellItem item, IShellItem folder, [MarshalAs(UnmanagedType.LPWStr)] string? name, IFileOperationProgressSink? sink);
    void MoveItems(nint items, IShellItem folder);
    void CopyItem(IShellItem item, IShellItem folder, [MarshalAs(UnmanagedType.LPWStr)] string? name, IFileOperationProgressSink? sink);
    void CopyItems(nint items, IShellItem folder);
    void DeleteItem(IShellItem item, IFileOperationProgressSink? sink);
    void DeleteItems(nint items);
    void NewItem(IShellItem folder, uint attributes, [MarshalAs(UnmanagedType.LPWStr)] string name, [MarshalAs(UnmanagedType.LPWStr)] string? template, IFileOperationProgressSink? sink);
    [PreserveSig] int PerformOperations();
    void GetAnyOperationsAborted([MarshalAs(UnmanagedType.Bool)] out bool aborted);
}

[ComImport, InterfaceType(ComInterfaceType.InterfaceIsIUnknown), Guid("04b0f1a7-9490-44bc-96e1-4296a31252e2")]
interface IFileOperationProgressSink
{
    void StartOperations();
    void FinishOperations(int result);
    void PreRenameItem(uint flags, IShellItem item, [MarshalAs(UnmanagedType.LPWStr)] string name);
    void PostRenameItem(uint flags, IShellItem item, [MarshalAs(UnmanagedType.LPWStr)] string name, int result, IShellItem? created);
    void PreMoveItem(uint flags, IShellItem item, IShellItem folder, [MarshalAs(UnmanagedType.LPWStr)] string name);
    void PostMoveItem(uint flags, IShellItem item, IShellItem folder, [MarshalAs(UnmanagedType.LPWStr)] string name, int result, IShellItem? created);
    void PreCopyItem(uint flags, IShellItem item, IShellItem folder, [MarshalAs(UnmanagedType.LPWStr)] string name);
    void PostCopyItem(uint flags, IShellItem item, IShellItem folder, [MarshalAs(UnmanagedType.LPWStr)] string name, int result, IShellItem? created);
    [PreserveSig] int PreDeleteItem(uint flags, IShellItem item);
    void PostDeleteItem(uint flags, IShellItem item, int result, IShellItem? created);
    void PreNewItem(uint flags, IShellItem folder, [MarshalAs(UnmanagedType.LPWStr)] string name);
    void PostNewItem(uint flags, IShellItem folder, [MarshalAs(UnmanagedType.LPWStr)] string name, [MarshalAs(UnmanagedType.LPWStr)] string template, uint attributes, int result, IShellItem? created);
    void UpdateProgress(uint total, uint done);
    void ResetTimer();
    void PauseTimer();
    void ResumeTimer();
}

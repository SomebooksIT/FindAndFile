using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows.Interop;
using Scatto.Core;

namespace Scatto;

/// <summary>Il menu classico di Windows, con le voci degli altri programmi.</summary>
sealed class ShellMenu : IDisposable
{
    static readonly HashSet<string> Ours = new(["delete", "rename", "cut", "copy", "paste"], StringComparer.OrdinalIgnoreCase);

    readonly IntPtr window;
    readonly IContextMenu menu;
    readonly IntPtr handle = CreatePopupMenu();

    ShellMenu(IntPtr window, IContextMenu menu)
    {
        (this.window, this.menu) = (window, menu);
        const uint canRename = 0x10;
        menu.QueryContextMenu(handle, 0, 1, 0x7FFF, canRename);
    }

    /// <summary>Null se Windows non ha un menu per questi elementi, per esempio perché stanno in cartelle diverse.</summary>
    public static ShellMenu? For(IntPtr window, IReadOnlyList<string> paths)
    {
        if (paths.Count == 0 || paths.Select(Path.GetDirectoryName).Distinct(StringComparer.OrdinalIgnoreCase).Count() > 1 || paths.Any(ShellInterop.IsAmbiguous)) return null;
        var ids = new List<IntPtr>();
        try
        {
            var children = new IntPtr[paths.Count];
            IShellFolder? parent = null;
            for (var i = 0; i < paths.Count; i++)
            {
                if (SHParseDisplayName(paths[i], 0, out var id, 0, out _) != 0) return null;
                ids.Add(id);
                if (SHBindToParent(id, typeof(IShellFolder).GUID, out var folder, out children[i]) != 0) return null;
                parent ??= folder;
            }
            return parent!.GetUIObjectOf(window, (uint)children.Length, children, typeof(IContextMenu).GUID, 0, out var found) == 0 ? new(window, (IContextMenu)found) : null;
        }
        finally { ids.ForEach(Marshal.FreeCoTaskMem); }
    }

    /// <summary>Apre in Esplora file la cartella che contiene l'elemento, con l'elemento selezionato. Falso se Windows non lo trova.</summary>
    public static bool ShowInExplorer(string path)
    {
        if (ShellInterop.IsAmbiguous(path) || SHParseDisplayName(path, 0, out var id, 0, out _) != 0) return false;
        try { return SHOpenFolderAndSelectItems(id, 0, 0, 0) == 0; }
        finally { Marshal.FreeCoTaskMem(id); }
    }

    /// <summary>Mostra il menu ed esegue la scelta. Restituisce invece il nome dei comandi che spettano a Scatto, così si possono annullare.</summary>
    /// <param name="x">In pixel dello schermo.</param>
    public string? Show(int x, int y)
    {
        const uint returnCommand = 0x100, rightButton = 2;
        var source = HwndSource.FromHwnd(window)!;
        source.AddHook(OnMessage);
        int command;
        try { command = TrackPopupMenuEx(handle, returnCommand | rightButton, x, y, window, 0); }
        finally { source.RemoveHook(OnMessage); }
        if (command <= 0) return null;
        if (VerbOf(command - 1) is { } verb && Ours.Contains(verb)) return verb.ToLowerInvariant();
        Invoke(command - 1);
        return null;
    }

    public void ShowProperties()
    {
        var verb = Marshal.StringToHGlobalAnsi("properties");
        try { Invoke(verb); }
        finally { Marshal.FreeHGlobal(verb); }
    }

    internal IEnumerable<string> Verbs()
    {
        for (var i = 0; i < GetMenuItemCount(handle); i++)
            if (GetMenuItemID(handle, i) is > 0 and < 0x8000 and var id && VerbOf(id - 1) is { } verb) yield return verb;
    }

    void Invoke(IntPtr verb)
    {
        const int showNormal = 1;
        var info = new InvokeInfo { Size = Marshal.SizeOf<InvokeInfo>(), Window = window, Verb = verb, Show = showNormal };
        menu.InvokeCommand(ref info); // se qualcosa va storto lo dice il programma a cui appartiene la voce
    }

    string? VerbOf(int command)
    {
        const uint unicodeVerb = 4;
        var text = new StringBuilder(256);
        return menu.GetCommandString(command, unicodeVerb, 0, text, (uint)text.Capacity) == 0 && text.Length > 0 ? text.ToString() : null;
    }

    /// <summary>I sottomenu come "Invia a" si riempiono mentre si aprono.</summary>
    IntPtr OnMessage(IntPtr hwnd, int message, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        const int initPopup = 0x117, drawItem = 0x2B, measureItem = 0x2C, menuChar = 0x120;
        if (message is not (initPopup or drawItem or measureItem or menuChar)) return 0;
        IntPtr result = 0;
        if (menu is IContextMenu3 three) handled = three.HandleMenuMsg2((uint)message, wParam, lParam, out result) == 0;
        else if (menu is IContextMenu2 two) handled = two.HandleMenuMsg((uint)message, wParam, lParam) == 0;
        return result;
    }

    public void Dispose()
    {
        DestroyMenu(handle);
        Marshal.ReleaseComObject(menu);
    }

    [StructLayout(LayoutKind.Sequential)]
    struct InvokeInfo { public int Size; public uint Mask; public IntPtr Window, Verb, Parameters, Directory; public int Show; public uint HotKey; public IntPtr Icon; }

    [ComImport, Guid("000214E6-0000-0000-C000-000000000046"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IShellFolder
    {
        void ParseDisplayName(); void EnumObjects(); void BindToObject(); void BindToStorage(); void CompareIDs(); void CreateViewObject(); void GetAttributesOf(); // non usati
        [PreserveSig] int GetUIObjectOf(IntPtr window, uint count, [MarshalAs(UnmanagedType.LPArray)] IntPtr[] items, in Guid id, IntPtr reserved, [MarshalAs(UnmanagedType.IUnknown)] out object found);
    }

    [ComImport, Guid("000214E4-0000-0000-C000-000000000046"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IContextMenu
    {
        [PreserveSig] int QueryContextMenu(IntPtr menu, uint index, uint first, uint last, uint flags);
        [PreserveSig] int InvokeCommand(ref InvokeInfo info);
        [PreserveSig] int GetCommandString(IntPtr command, uint type, IntPtr reserved, [MarshalAs(UnmanagedType.LPWStr)] StringBuilder name, uint size);
    }

    [ComImport, Guid("000214F4-0000-0000-C000-000000000046"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IContextMenu2
    {
        void Query(); void Invoke(); void GetString();
        [PreserveSig] int HandleMenuMsg(uint message, IntPtr wParam, IntPtr lParam);
    }

    [ComImport, Guid("BCFCE0A0-EC17-11D0-8D10-00A0C90F2719"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IContextMenu3
    {
        void Query(); void Invoke(); void GetString(); void Handle();
        [PreserveSig] int HandleMenuMsg2(uint message, IntPtr wParam, IntPtr lParam, out IntPtr result);
    }

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)] static extern int SHParseDisplayName(string name, IntPtr context, out IntPtr id, uint wanted, out uint attributes);
    [DllImport("shell32.dll")] static extern int SHOpenFolderAndSelectItems(IntPtr folder, uint count, IntPtr items, uint flags);
    [DllImport("shell32.dll")] static extern int SHBindToParent(IntPtr id, in Guid type, out IShellFolder folder, out IntPtr child);
    [DllImport("user32.dll")] static extern IntPtr CreatePopupMenu();
    [DllImport("user32.dll")] static extern bool DestroyMenu(IntPtr menu);
    [DllImport("user32.dll")] static extern int GetMenuItemCount(IntPtr menu);
    [DllImport("user32.dll")] static extern int GetMenuItemID(IntPtr menu, int position);
    [DllImport("user32.dll")] static extern int TrackPopupMenuEx(IntPtr menu, uint flags, int x, int y, IntPtr window, IntPtr excluded);
}

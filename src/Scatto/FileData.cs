using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using Scatto.Core;

namespace Scatto;

/// <summary>I file negli appunti e nel trascinamento, nel formato di Esplora file.</summary>
static class FileData
{
    const string Preferred = "Preferred DropEffect";

    /// <summary>I file che si stanno trascinando da un pannello di Scatto; null se arrivano da un altro programma.</summary>
    public static IReadOnlyList<string>? Dragging { get; private set; }

    /// <param name="cut">Solo per gli appunti. Nel trascinamento non si indica nulla: decide chi riceve.</param>
    public static DataObject Create(IReadOnlyList<string> paths, bool? cut = null)
    {
        var data = new DataObject();
        data.SetData(DataFormats.FileDrop, paths.ToArray());
        if (cut is not null)
            data.SetData(Preferred, new MemoryStream(BitConverter.GetBytes((int)(cut.Value ? DragDropEffects.Move : DragDropEffects.Copy | DragDropEffects.Link))));
        return data;
    }

    public static (IReadOnlyList<string> Paths, bool Cut) Read(IDataObject? data)
    {
        if (data?.GetDataPresent(DataFormats.FileDrop) != true || data.GetData(DataFormats.FileDrop) is not string[] paths) return ([], false);
        var bytes = new byte[4];
        if (data.GetData(Preferred) is MemoryStream stream) _ = stream.Read(bytes, 0, 4);
        var effect = (DragDropEffects)BitConverter.ToInt32(bytes);
        return (paths, effect.HasFlag(DragDropEffects.Move) && !effect.HasFlag(DragDropEffects.Copy));
    }

    /// <summary>Falso se un altro programma sta usando gli appunti.</summary>
    public static bool ToClipboard(IReadOnlyList<string> paths, bool cut)
    {
        try { Clipboard.SetDataObject(Create(paths, cut), copy: true); return true; }
        catch (COMException) { return false; }
    }

    public static (IReadOnlyList<string> Paths, bool Cut) FromClipboard()
    {
        try { return Read(Clipboard.GetDataObject()); }
        catch (COMException) { return ([], false); }
    }

    public static void ClearClipboard()
    {
        try { Clipboard.Clear(); } catch (COMException) { }
    }

    /// <summary>Trascina fino al rilascio. L'esito non conta: chi riceve i file fa tutto da sé.</summary>
    public static void Drag(UIElement from, IReadOnlyList<string> paths)
    {
        Dragging = paths;
        try { DragDrop.DoDragDrop(from, Create(paths), DragDropEffects.Copy | DragDropEffects.Move | DragDropEffects.Link); }
        finally { Dragging = null; }
    }

    /// <summary>Che cosa succederebbe rilasciando qui; intanto mostra il puntatore giusto.</summary>
    public static JobKind? Over(DragEventArgs e, string? target, out IReadOnlyList<string> paths)
    {
        paths = Dragging ?? Read(e.Data).Paths;
        var kind = DropRules.Decide(paths, target, e.KeyStates.HasFlag(DragDropKeyStates.ControlKey), e.KeyStates.HasFlag(DragDropKeyStates.ShiftKey),
            e.AllowedEffects.HasFlag(DragDropEffects.Move));
        e.Effects = kind switch { JobKind.Copy => DragDropEffects.Copy, JobKind.Move => DragDropEffects.Move, _ => DragDropEffects.None };
        e.Handled = true;
        return kind;
    }
}

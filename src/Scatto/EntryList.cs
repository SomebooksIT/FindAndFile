using System.Windows.Controls;
using Scatto.Core;

namespace Scatto;

/// <summary>Una ListView che sa selezionare molti elementi in una volta sola.</summary>
public sealed class EntryList : ListView
{
    // WPF impiega un tempo che cresce col quadrato della selezione: oltre questo numero la finestra si bloccherebbe per secondi.
    const int MaxPartialSelection = 5000;

    public void Select(IReadOnlyList<Entry> entries)
    {
        if (entries.Count == 0 || entries.Count > MaxPartialSelection && entries.Count < Items.Count) UnselectAll();
        else if (entries.Count == Items.Count) SelectAll();
        else SetSelectedItems(entries);
    }

    /// <summary>Dopo un tasto WPF seleziona solo la riga che riceve il fuoco: qui la selezione resta com'è.</summary>
    public void FocusRow(ListViewItem row)
    {
        Entry[] selected = [.. SelectedItems.Cast<Entry>()];
        row.Focus();
        if (SelectedItems.Count != selected.Length) Select(selected);
    }

    // Ciò che WPF farebbe alla pressione, per chi deve deciderlo al rilascio.

    /// <summary>Un clic: solo questo.</summary>
    public void Choose(Entry item)
    {
        SetSelectedItems(new[] { item }); // SelectedItem non basta: se è già il primo dei selezionati, WPF lascia anche gli altri
        StartFrom(item);
    }

    /// <summary>Ctrl+clic: lo aggiunge o lo toglie.</summary>
    public void Toggle(Entry item)
    {
        if (!SelectedItems.Contains(item)) SelectedItems.Add(item);
        else SelectedItems.Remove(item);
        StartFrom(item);
    }

    /// <summary>Maiusc+clic: tutto ciò che sta tra il punto di partenza e questo.</summary>
    public void SelectTo(Entry item)
    {
        var to = Items.IndexOf(item);
        var from = Items.Cast<Entry>().ToList().FindIndex(e => e.Path == start?.Path); // per percorso: intanto possono essere cambiati peso o data
        if (from < 0) from = to;
        Select([.. Items.Cast<Entry>().Skip(Math.Min(from, to)).Take(Math.Abs(from - to) + 1)]);
        StartFrom((Entry)Items[from]);
    }

    /// <summary>L'elemento da cui parte la prossima selezione con Maiusc. Quello di WPF si può scrivere ma non rileggere.</summary>
    public void StartFrom(Entry item)
    {
        start = item;
        if (ItemContainerGenerator.ContainerFromItem(item) is not null) AnchorItem = item; // fuori vista, WPF non lo accetta
    }

    Entry? start;

    protected override void OnSelectionChanged(SelectionChangedEventArgs e)
    {
        base.OnSelectionChanged(e);
        if (SelectedItems.Count == 1) start = (Entry)SelectedItems[0]!;
    }
}

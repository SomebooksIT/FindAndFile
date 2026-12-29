using System.IO;
using System.Windows;
using System.Windows.Controls;
using Microsoft.Win32;
using Scatto.Core;

namespace Scatto;

/// <summary>Una sola finestra per le domande: con una casella per i nomi, senza per le conferme.</summary>
public partial class Question : Window
{
    Func<string, NameCheck>? check;

    Question(string title, Window? owner)
    {
        InitializeComponent();
        Title = title;
        if (owner is { IsVisible: true }) Owner = owner;
        else WindowStartupLocation = WindowStartupLocation.CenterScreen;
    }

    internal static Question ForName(Window? owner, string title, string proposal, Func<string, NameCheck> check)
    {
        var window = new Question(title, owner) { check = check };
        window.Text.Text = T("Scrivi il nome:", "Type the name:");
        window.Yes.Content = title.StartsWith(T("Rinomina", "Rename")) ? T("Rinomina", "Rename") : T("Crea", "Create");
        window.Answer.Text = proposal;
        // Pronta da riscrivere, ma senza toccare l'estensione.
        window.Loaded += (_, _) =>
        {
            window.Answer.Focus();
            var stem = Path.GetFileNameWithoutExtension(proposal).Length;
            window.Answer.Select(0, stem > 0 && !title.Contains(T("cartella", "folder")) ? stem : proposal.Length);
        };
        return window;
    }

    internal static Question ForConfirm(Window? owner, string title, string text, string yes)
    {
        var window = new Question(title, owner);
        window.Text.Text = text;
        window.Yes.Content = yes;
        window.Answer.Visibility = window.Problem.Visibility = Visibility.Collapsed;
        // Invio dato per abitudine non deve far perdere nulla.
        (window.Yes.IsDefault, window.No.IsDefault) = (false, true);
        window.Loaded += (_, _) => window.No.Focus();
        return window;
    }

    /// <summary>Una risposta, con una nota più in piccolo su che cosa fa il pulsante.</summary>
    internal static Question ForInfo(Window? owner, string title, string text, string note, string more)
    {
        var window = ForConfirm(owner, title, text, more);
        window.Problem.Text = note;
        window.Problem.Visibility = Visibility.Visible;
        window.No.Content = T("Chiudi", "Close");
        return window;
    }

    public static Dialogs Dialogs(Window owner) => new(
        (title, proposal, check) => ForName(owner, title, proposal, check) is var window && window.ShowDialog() == true ? window.Answer.Text : null,
        (title, text, yes) => ForConfirm(owner, title, text, yes).ShowDialog() == true,
        (title, start) =>
        {
            var picker = new OpenFolderDialog { Title = title, InitialDirectory = start };
            return picker.ShowDialog(owner) == true ? picker.FolderName : null;
        });

    void OnTextChanged(object sender, TextChangedEventArgs e)
    {
        if (check is null) return;
        var (error, warning) = check(Answer.Text);
        Problem.Text = error ?? warning ?? "";
        Yes.IsEnabled = error is null;
    }

    void OnYes(object sender, RoutedEventArgs e) => DialogResult = true;
}

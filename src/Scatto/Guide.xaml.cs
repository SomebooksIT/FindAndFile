using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using Scatto.Core;

namespace Scatto;

/// <summary>Le poche cose da sapere, al primo avvio e con F1.</summary>
public partial class Guide : UserControl
{
    internal Autostart Autostart { get; set; } = new(Path.Combine(AppContext.BaseDirectory, "FindAndFile.exe"));

    public Guide() => InitializeComponent();

    public event Action? Closed;
    public event Action<bool>? UpdatesChosen;
    public event Action? UpdatesRequested;

    public void Open(bool checkUpdates)
    {
        NotifyUpdates.IsChecked = checkUpdates;
        VersionText.Text = T("Versione ", "Version ") + typeof(Guide).Assembly.GetName().Version!.ToString(3);
        StartWithWindows.IsChecked = Autostart.IsOn;
        Visibility = Visibility.Visible;
        UpdateLayout();
        StartButton.Focus();
    }

    void Close()
    {
        Visibility = Visibility.Collapsed;
        Closed?.Invoke();
    }

    void OnAutostart(object sender, RoutedEventArgs e)
    {
        try { Autostart.IsOn = StartWithWindows.IsChecked == true; }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or System.Security.SecurityException) { StartWithWindows.IsChecked = Autostart.IsOn; }
    }

    void OnNotifyUpdates(object sender, RoutedEventArgs e) => UpdatesChosen?.Invoke(NotifyUpdates.IsChecked == true);

    void OnCheckNow(object sender, RoutedEventArgs e)
    {
        Close(); // la risposta arriva nella finestra
        UpdatesRequested?.Invoke();
    }

    void OnClose(object sender, RoutedEventArgs e) => Close();
    void OnOutsideClick(object sender, MouseButtonEventArgs e) => Close();

    void OnKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Escape) return;
        e.Handled = true;
        Close();
    }
}

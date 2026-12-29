using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Threading;
using Forms = System.Windows.Forms;

namespace Scatto;

/// <summary>Tiene l'app pronta in background: chiudere nasconde, Ctrl+Alt+F o una seconda istanza richiamano.</summary>
sealed class Residency : IDisposable
{
    const string ShowEvent = @"Local\FindAndFile.Show";
    const string QuitEvent = @"Local\FindAndFile.Exit"; // lo usa l'installazione: setup/FindAndFile.iss
    const int HotkeyId = 1, WmHotkey = 0x0312;
    const uint ModAlt = 1, ModControl = 2, ModNoRepeat = 0x4000;

    readonly MainWindow window;
    readonly EventWaitHandle showSignal = new(false, EventResetMode.AutoReset, ShowEvent);
    readonly EventWaitHandle quitSignal = new(false, EventResetMode.AutoReset, QuitEvent);
    readonly RegisteredWaitHandle showWait, quitWait;
    readonly HwndSource source;
    Forms.NotifyIcon? tray;

    public event Action? ExitRequested;
    public event Action? UpdatesRequested;
    /// <summary>L'installazione chiede di chiudere, senza domande all'utente.</summary>
    public event Action? QuitRequested;
    public bool HotkeyRegistered { get; }

    public Residency(MainWindow window)
    {
        this.window = window;
        showWait = ThreadPool.RegisterWaitForSingleObject(showSignal,
            (_, _) => window.Dispatcher.BeginInvoke(Show), null, Timeout.Infinite, executeOnlyOnce: false);
        quitWait = ThreadPool.RegisterWaitForSingleObject(quitSignal,
            (_, _) => window.Dispatcher.BeginInvoke(() => QuitRequested?.Invoke()), null, Timeout.Infinite, executeOnlyOnce: false);

        source = HwndSource.FromHwnd(new WindowInteropHelper(window).EnsureHandle())!;
        source.AddHook(OnMessage);
        HotkeyRegistered = RegisterHotKey(source.Handle, HotkeyId, ModControl | ModAlt | ModNoRepeat, 'F');

        window.Closing += OnClosing;
        window.ContentRendered += (_, _) =>
            window.Dispatcher.BeginInvoke(CreateTrayIcon, DispatcherPriority.ApplicationIdle);
    }

    /// <summary>Chiede all'istanza già aperta di mostrarsi.</summary>
    public static void SignalRunningInstance()
    {
        AllowSetForegroundWindow(-1);
        using var signal = new EventWaitHandle(false, EventResetMode.AutoReset, ShowEvent);
        signal.Set();
    }

    public void Show()
    {
        window.Show();
        if (window.WindowState == WindowState.Minimized) window.WindowState = WindowState.Normal;
        window.Activate();
        window.FocusSearch(); // dopo Activate, che ridà il fuoco all'ultimo elemento usato
        RenderMark.AfterNextFrame("shown");
    }

    public void Hide() => window.Hide();

    // Application.Shutdown ignora Cancel, quindi "Esci" e la chiusura di Windows funzionano.
    void OnClosing(object? sender, CancelEventArgs e)
    {
        e.Cancel = true;
        Hide();
    }

    IntPtr OnMessage(IntPtr hwnd, int message, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        if (message == WmHotkey && wParam == HotkeyId)
        {
            handled = true;
            Show();
        }
        return IntPtr.Zero;
    }

    public void CreateTrayIcon()
    {
        if (tray is not null) return;
        var menu = new Forms.ContextMenuStrip();
        menu.Items.Add(T("Apri FindAndFile", "Open FindAndFile"), null, (_, _) => Show());
        menu.Items.Add(T("Cerca aggiornamenti", "Check for updates"), null, (_, _) => { Show(); UpdatesRequested?.Invoke(); });
        menu.Items.Add(T("Esci", "Exit"), null, (_, _) => ExitRequested?.Invoke());
        tray = new Forms.NotifyIcon
        {
            Icon = System.Drawing.Icon.ExtractAssociatedIcon(Environment.ProcessPath!),
            Text = "FindAndFile",
            ContextMenuStrip = menu,
            Visible = true,
        };
        tray.MouseClick += (_, e) => { if (e.Button == Forms.MouseButtons.Left) Show(); };
    }

    public void Dispose()
    {
        window.Closing -= OnClosing;
        UnregisterHotKey(source.Handle, HotkeyId);
        showWait.Unregister(null);
        showSignal.Dispose();
        quitWait.Unregister(null);
        quitSignal.Dispose();
        tray?.Dispose();
    }

    [DllImport("user32.dll", SetLastError = true)] static extern bool RegisterHotKey(IntPtr hwnd, int id, uint modifiers, uint key);
    [DllImport("user32.dll")] static extern bool UnregisterHotKey(IntPtr hwnd, int id);
    [DllImport("user32.dll")] static extern bool AllowSetForegroundWindow(int processId);
}

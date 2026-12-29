using System.IO;
using System.Windows;
using System.Windows.Threading;
using Scatto.Core;

namespace Scatto;

public partial class App : Application
{
    Mutex? instance; // lo libera Windows a processo finito: chi installa aspetta quello
    Residency? residency;
    MainWindow? window;
    JobRunner? runner;

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        instance = new Mutex(true, @"Local\FindAndFile", out var first);
        var hidden = e.Args.Contains(Autostart.Hidden);
        if (!first)
        {
            if (!hidden) Residency.SignalRunningInstance();
            Shutdown();
            return;
        }

        DispatcherUnhandledException += OnUnexpectedError;
        window = new MainWindow(Session.DefaultFile, runner = new(Path.Combine(Path.GetDirectoryName(Session.DefaultFile)!, "operazioni"), Environment.ProcessPath!));
        residency = new Residency(window);
        residency.ExitRequested += async () => { if (await window.CanExitAsync()) Shutdown(); };
        residency.QuitRequested += async () => { await window.WaitIdleAsync(); Shutdown(); };
        // solo la copia installata: aggiornarne un'altra ne creerebbe una seconda
        if (File.Exists(Path.Combine(AppContext.BaseDirectory, "unins000.exe"))) window.StartUpdates(new(new(), typeof(App).Assembly.GetName().Version!, Path.Combine(Path.GetDirectoryName(Session.DefaultFile)!, "aggiornamento")));
        residency.UpdatesRequested += async () => await window.CheckUpdatesAsync(asked: true);
        if (!residency.HotkeyRegistered)
            window.ShowStatus(T("Ctrl+Alt+F è già usata da un altro programma.", "Ctrl+Alt+F is already used by another program."));
        if (hidden) residency.CreateTrayIcon();
        else window.Show();
    }

    /// <summary>Ultima difesa: un errore imprevisto si annota e si dice, senza chiudere l'app.</summary>
    void OnUnexpectedError(object sender, DispatcherUnhandledExceptionEventArgs e)
    {
        var file = Path.Combine(Path.GetDirectoryName(Session.DefaultFile)!, "errori.txt");
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(file)!);
            File.AppendAllText(file, $"{DateTime.Now:s} {e.Exception}{Environment.NewLine}{Environment.NewLine}");
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException) { }
        window?.ShowStatus(T($"Si è verificato un errore imprevisto. I dettagli sono in {file}", $"An unexpected error occurred. Details are in {file}"));
        e.Handled = window is { IsLoaded: true }; // se la finestra non c'è ancora, meglio chiudersi che restare invisibili
    }

    protected override void OnExit(ExitEventArgs e)
    {
        window?.SaveSession();
        window?.StopSearches();
        runner?.Dispose();
        residency?.Dispose();
        base.OnExit(e);
    }
}

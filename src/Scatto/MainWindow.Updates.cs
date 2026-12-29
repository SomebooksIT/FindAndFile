using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Net.Http;
using System.Windows;
using System.Windows.Threading;
using Scatto.Core;

namespace Scatto;

/// <summary>L'avviso di una versione nuova e l'aggiornamento con un clic.</summary>
public partial class MainWindow
{
    readonly DispatcherTimer updateTimer = new() { Interval = TimeSpan.FromMinutes(1) };
    Updates? updates; // null nei test che non ne parlano: niente rete
    Release? update;
    CancellationTokenSource? updating;
    bool checkUpdates, checking;
    DateTime? lastCheck; // null anche quando c'è un aggiornamento in attesa: si ricorda al prossimo avvio
    DateTime nextCheck;

    /// <summary>Avvia l'installazione e ne aspetta la fine. Di solito non torna: l'installazione chiude l'app e la riapre.</summary>
    internal Func<string, Task> Install { get; set; } = async file =>
    {
        // Parametri di setup/FindAndFile.iss. Everything non si ripropone: chi non l'ha voluto lo ha già detto.
        using var setup = Process.Start(new ProcessStartInfo(file, ["/SILENT", "/MERGETASKS=!everything", "/AGGIORNA=1"]) { UseShellExecute = false })!;
        await setup.WaitForExitAsync();
    };

    internal void StartUpdates(Updates updates)
    {
        this.updates = updates;
        nextCheck = lastCheck is { } last && last <= DateTime.Now ? last.AddDays(1) : default;
        updateTimer.Tick += async (_, _) => await CheckUpdatesIfDueAsync();
        updateTimer.Start();
    }

    internal Task CheckUpdatesIfDueAsync() =>
        guideSeen && checkUpdates && DateTime.Now >= nextCheck ? CheckUpdatesAsync(asked: false) : Task.CompletedTask;

    internal async Task CheckUpdatesAsync(bool asked)
    {
        if (updates is null && asked) ShowStatus(T("Questa copia non è installata: gli aggiornamenti valgono solo per quella installata.", "This copy is not installed: updates only apply to the installed one."), isProblem: false);
        if (updates is null || checking || updating is not null) return;
        checking = true;
        if (asked) ShowStatus(T("Sto cercando aggiornamenti…", "Checking for updates…"), isProblem: false);
        try
        {
            var found = await updates.CheckAsync(default);
            if (updating is not null) return; // intanto l'utente ha premuto "Aggiorna"
            update = found;
            nextCheck = DateTime.Now.AddDays(1);
            lastCheck = update is null ? DateTime.Now : null;
            saveTimer.Start();
            ShowUpdate();
            if (asked && update is null) ShowStatus(T($"Hai già l'ultima versione ({updates.Current}).", $"You already have the latest version ({updates.Current})."), isProblem: false);
            else if (asked) ClearMessage();
        }
        catch (Exception e) when (e is HttpRequestException or OperationCanceledException or IOException)
        {
            nextCheck = DateTime.Now.AddHours(1);
            if (asked) ShowStatus(T("Non riesco a chiedere a GitHub se c'è una versione nuova. Controlla la connessione e riprova.", "GitHub could not be asked for a new version. Check your connection and try again."));
        }
        finally { checking = false; }
    }

    void ShowUpdate()
    {
        UpdateBar.Visibility = update is null ? Visibility.Collapsed : Visibility.Visible;
        UpdateButton.Visibility = UpdateLater.Visibility = Visibility.Visible;
        UpdateLater.Content = T("Più tardi", "Later");
        UpdateText.Text = T($"È disponibile FindAndFile {update?.Version}.", $"FindAndFile {update?.Version} is available.");
    }

    void OnUpdateLater(object sender, RoutedEventArgs e)
    {
        if (updating is not null) updating.Cancel();
        else UpdateBar.Visibility = Visibility.Collapsed;
    }

    async void OnUpdate(object sender, RoutedEventArgs e)
    {
        if (updates is null || update is null || updating is not null) return;
        using var stop = updating = new();
        string? problem = null;
        try
        {
            UpdateButton.Visibility = Visibility.Collapsed;
            UpdateLater.Content = T("Annulla", "Cancel");
            UpdateText.Text = T("Sto scaricando l'aggiornamento…", "Downloading the update…");
            var downloading = true;
            var progress = new Progress<int>(p => { if (downloading) UpdateText.Text = T($"Sto scaricando l'aggiornamento… {p}%", $"Downloading the update… {p}%"); });
            var file = await updates.DownloadAsync(update, progress, stop.Token);
            downloading = false;
            UpdateText.Text = T("Aspetto la fine delle operazioni sui file, poi installo l'aggiornamento…", "Waiting for file operations to finish, then the update will be installed…");
            if (!await CanExitAsync(stop.Token)) return;
            stop.Token.ThrowIfCancellationRequested();
            UpdateLater.Visibility = Visibility.Collapsed;
            UpdateText.Text = T("Sto installando l'aggiornamento. FindAndFile si chiude e si riapre da solo.", "Installing the update. FindAndFile will close and reopen by itself.");
            await Install(file);
            problem = T("L'aggiornamento non è stato installato. Puoi riprovare.", "The update was not installed. You can try again.");
        }
        catch (OperationCanceledException) when (stop.IsCancellationRequested) { }
        catch (InvalidDataException) { problem = T("Il file scaricato è rovinato e non l'ho installato. Riprova.", "The downloaded file is damaged, so it was not installed. Try again."); }
        catch (Win32Exception) { problem = T($"Windows non ha permesso di installare l'aggiornamento. Puoi scaricarlo da {Updates.Page}", $"Windows did not allow the update to be installed. You can download it from {Updates.Page}"); }
        catch (Exception error) when (error is HttpRequestException or OperationCanceledException or IOException or UnauthorizedAccessException)
        {
            problem = T("Non riesco a scaricare l'aggiornamento. Controlla la connessione e lo spazio sul disco, poi riprova.", "The update could not be downloaded. Check your connection and disk space, then try again.");
        }
        finally
        {
            updating = null;
            ShowUpdate();
        }
        if (problem is not null) ShowStatus(problem);
    }
}

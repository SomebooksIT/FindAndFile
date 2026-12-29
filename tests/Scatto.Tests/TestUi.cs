using System.Windows;
using System.Windows.Threading;

namespace Scatto.Tests;

/// <summary>WPF ammette una sola Application per processo: i test dell'interfaccia usano tutti questa, sul suo thread.</summary>
static class TestUi
{
    public static readonly Dispatcher Ui = StartUi();

    static Dispatcher StartUi()
    {
        AppDomain.CurrentDomain.ProcessExit += (_, _) => Program.CloseAtOnce(); // gli esiti sono già stati consegnati
        var ready = new TaskCompletionSource<Dispatcher>();
        var thread = new Thread(() =>
        {
            // Non App: il suo avvio aprirebbe la finestra vera e userebbe la sessione dell'utente.
#pragma warning disable WPF0001
            new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown, ThemeMode = ThemeMode.System }
                .Resources.MergedDictionaries.Add(new() { Source = new("pack://application:,,,/FindAndFile;component/Styles.xaml") });
#pragma warning restore WPF0001
            ready.SetResult(Dispatcher.CurrentDispatcher);
            Dispatcher.Run();
        }) { IsBackground = true };
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        return ready.Task.Result;
    }

    public static async Task Settle() => await Dispatcher.CurrentDispatcher.InvokeAsync(() => { }, DispatcherPriority.ContextIdle);
}

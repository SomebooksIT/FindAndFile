using System.Diagnostics;
using System.IO;
using Scatto.Core;

namespace Scatto;

static class Program
{
    /// <summary>Lo stesso eseguibile fa da finestra o, con un argomento, da esecutore di una sola operazione sui file.</summary>
    [STAThread]
    static int Main(string[] args)
    {
        if (args is [JobRunner.Argument, var file])
        {
            if (!File.Exists(file)) return 1;
            // continua anche se la finestra muore: l'installazione (setup/FindAndFile.iss) deve saperlo
            using var working = new Mutex(false, @"Local\FindAndFile.Job");
            JobHost.Run(file);
            return 0;
        }
        var app = new App();
        app.InitializeComponent();
        app.Run();
        CloseAtOnce();
        return 0;
    }

    /// <summary>
    /// Da chiamare per ultimo, a tutto salvato. Dopo aver disegnato un PDF, una chiusura normale può bloccarsi per sempre
    /// nel driver grafico Intel (igd10um64xe.dll) con un nucleo del processore al massimo: così il driver non viene interpellato.
    /// </summary>
    internal static void CloseAtOnce() => Process.GetCurrentProcess().Kill();
}

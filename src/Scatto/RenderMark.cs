using System.Windows.Media;
using Scatto.Core;

namespace Scatto;

static class RenderMark
{
    /// <summary>Registra il momento in cui il prossimo fotogramma è stato disegnato: il secondo Rendering prova che il primo è concluso.</summary>
    public static void AfterNextFrame(string name)
    {
        TimeSpan? first = null;
        void OnRendering(object? sender, EventArgs e)
        {
            // WPF può segnalare più volte lo stesso fotogramma.
            var time = ((RenderingEventArgs)e).RenderingTime;
            if (first is null) { first = time; return; }
            if (time == first) return;
            CompositionTarget.Rendering -= OnRendering;
            Bench.Mark(name);
        }
        CompositionTarget.Rendering += OnRendering;
    }
}

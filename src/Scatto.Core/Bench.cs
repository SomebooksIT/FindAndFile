using System.Diagnostics;

namespace Scatto.Core;

public static class Bench
{
    /// <summary>Segna un istante per tools/bench.ps1. Non fa nulla se SCATTO_BENCH non è impostata.</summary>
    public static void Mark(string name)
    {
        var now = Stopwatch.GetTimestamp();
        if (Environment.GetEnvironmentVariable("SCATTO_BENCH") is { Length: > 0 } file)
            File.AppendAllText(file, $"{name} {now}{Environment.NewLine}");
    }
}

using System.Diagnostics;
using Scatto.Core;

namespace Scatto.Tests;

[TestClass]
public class BenchTests
{
    [TestMethod]
    public void MarkAppendsNameAndTimestampOnlyWhenEnabled()
    {
        var file = Path.GetTempFileName();
        try
        {
            Environment.SetEnvironmentVariable("SCATTO_BENCH", null);
            Bench.Mark("off");
            Environment.SetEnvironmentVariable("SCATTO_BENCH", file);
            var before = Stopwatch.GetTimestamp();
            Bench.Mark("rendered");

            var parts = File.ReadAllLines(file).Single().Split(' ');
            Assert.AreEqual("rendered", parts[0]);
            Assert.IsGreaterThanOrEqualTo(before, long.Parse(parts[1]));
        }
        finally
        {
            Environment.SetEnvironmentVariable("SCATTO_BENCH", null);
            File.Delete(file);
        }
    }
}

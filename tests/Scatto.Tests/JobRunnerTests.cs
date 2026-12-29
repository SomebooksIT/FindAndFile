using System.Diagnostics;
using Scatto.Core;

namespace Scatto.Tests;

/// <summary>Con il vero FindAndFile.exe nel processo separato. Le operazioni scelte non aprono finestre.</summary>
[TestClass, DoNotParallelize]
public class JobRunnerTests : OperationsTestBase
{
    static readonly string Exe = Path.Combine(AppContext.BaseDirectory, "FindAndFile.exe");
    JobRunner NewRunner() => new(Logs, Exe);

    [TestMethod]
    public async Task RunsAJobAndUndoesIt()
    {
        var file = temp.Text(@"t\da\uno.txt", "1");
        temp.Folder(@"t\a");
        var before = Tree("t");
        using var runner = NewRunner();
        var changes = 0;
        runner.Changed += () => changes++;
        var running = runner.RunAsync(new(JobKind.Move, [file], At(@"t\a")));
        Assert.AreEqual(1, runner.Running);
        var log = await running;
        Assert.AreEqual(0, runner.Running);
        Assert.AreEqual(new JobEnd(false, null), log.End);
        Assert.AreEqual(log.File, runner.Last!.File);
        Assert.IsGreaterThanOrEqualTo(2, changes);

        Assert.IsNull((await runner.UndoAsync())!.End!.Error);
        Assert.AreEqual(before, Tree("t"));
        Assert.IsNull(runner.Last);
        Assert.IsNull(await runner.UndoAsync());
    }

    [TestMethod]
    public async Task JobsRunTogetherAndTheLastFinishedIsUndoneFirst()
    {
        var (a, b) = (temp.Folder("a"), temp.Folder("b"));
        using var runner = NewRunner();
        var logs = await Task.WhenAll(runner.RunAsync(new(JobKind.NewFolder, [], a, "x")), runner.RunAsync(new(JobKind.NewFolder, [], b, "x")));
        await runner.IdleAsync();
        Assert.IsTrue(Directory.Exists(At(@"a\x")) && Directory.Exists(At(@"b\x")));
        var undone = new[] { (await runner.UndoAsync())!, (await runner.UndoAsync())! };
        Assert.IsFalse(Directory.Exists(At(@"a\x")) || Directory.Exists(At(@"b\x")));
        DeleteFromBin([.. undone.SelectMany(u => u.Done).Select(s => s.Result!)]);
    }

    [TestMethod]
    public async Task ARefusedUndoCanBeRetried()
    {
        var file = temp.Text(@"t\da\uno.txt", "1");
        temp.Folder(@"t\a");
        using var runner = NewRunner();
        await runner.RunAsync(new(JobKind.NewFolder, [], At("t"), "altra"));
        await runner.RunAsync(new(JobKind.Move, [file], At(@"t\a")));
        File.WriteAllText(file, "occupato");
        StringAssert.Contains((await runner.UndoAsync())!.End!.Error, "c'è già");
        Assert.AreEqual(JobKind.Move, runner.Last!.Job.Kind);
        File.Delete(file);
        Assert.IsNull((await runner.UndoAsync())!.End!.Error);
        Assert.AreEqual("1", File.ReadAllText(file));
        Assert.AreEqual(JobKind.NewFolder, runner.Last!.Job.Kind);
    }

    [TestMethod]
    public async Task WhatCannotBeUndoneIsLeftAfterTheSecondTry()
    {
        var file = temp.Text(@"t\da\uno.txt", "1");
        temp.Folder(@"t\a");
        using var runner = NewRunner();
        await runner.RunAsync(new(JobKind.Move, [file], At(@"t\a")));
        await runner.RunAsync(new(JobKind.Rename, [At(@"t\a\uno.txt")], Name: "due.txt"));
        File.Delete(At(@"t\a\due.txt"));
        for (var i = 0; i < 2; i++) StringAssert.Contains((await runner.UndoAsync())!.End!.Error, "non è più dove");
        Assert.AreEqual(JobKind.Move, runner.Last!.Job.Kind);
    }

    [TestMethod]
    public async Task HistorySurvivesACrashButNotANormalExit()
    {
        var file = temp.Text(@"t\da\uno.txt", "1");
        temp.Folder(@"t\a");
        await NewRunner().RunAsync(new(JobKind.Move, [file], At(@"t\a"))); // senza Dispose: come un arresto anomalo
        File.WriteAllText(Path.Combine(Logs, "rotto.jsonl"), "{");
        using (var again = NewRunner())
        {
            Assert.AreEqual(JobKind.Move, again.Last!.Job.Kind);
            Assert.IsNull((await again.UndoAsync())!.End!.Error);
            Assert.AreEqual("uno.txt=1", Tree(@"t\da"));
            await again.RunAsync(new(JobKind.Move, [file], At(@"t\a")));
        }
        Assert.IsNull(NewRunner().Last);
        Assert.IsEmpty(Directory.GetFiles(Logs));
    }

    [TestMethod]
    public async Task AProgramThatCannotStartIsReported()
    {
        var file = temp.Text(@"t\uno.txt", "1");
        using var runner = new JobRunner(Logs, At("manca.exe"));
        var log = await runner.RunAsync(new(JobKind.Delete, [file]));
        Assert.IsNotNull(log.End!.Error);
        Assert.IsTrue(File.Exists(file));
        Assert.IsNull(runner.Last);
    }

    [TestMethod]
    public async Task AProcessKilledHalfwayIsReported()
    {
        using var runner = new JobRunner(Logs, Path.Combine(Environment.SystemDirectory, "whoami.exe")); // esce subito senza fare nulla
        var log = await runner.RunAsync(new(JobKind.Copy, [temp.Text(@"t\uno.txt", "1")], temp.Folder("a")));
        StringAssert.Contains(log.End!.Error, "interrotta di colpo");
    }

    [TestMethod]
    public void NothingStrangeHappensWithoutAValidJob()
    {
        using var process = Process.Start(new ProcessStartInfo(Exe, ["--operazione", At("manca.jsonl")]))!;
        Assert.IsTrue(process.WaitForExit(10_000));
        Assert.AreNotEqual(0, process.ExitCode);
    }
}

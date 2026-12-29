using System.IO;
using System.Text.RegularExpressions;
using System.Diagnostics;
using NekoCapture.Capture;

namespace NekoCapture.HeadlessTests;

static partial class Program
{
    static void TestPickerTiming()
    {
        string path = Path.Combine(_output, "wake-timing.log");
        var off = new RunContext();
        Require(PickerTiming.Begin(off) == null && !File.Exists(path), "Disabled timing initialized a log.");
        long ms = Stopwatch.Frequency / 1000;
        long now = Stopwatch.GetTimestamp();
        string[] message = ["--run-binding", "private-chord", "wake1", (now - 50 * ms).ToString(), "8",
            (now - 46 * ms).ToString(), (now - 34 * ms).ToString(), (now - 20 * ms).ToString(), "2"];
        PickerTiming.Start(_output);
        try
        {
            PickerTiming.NoteIdle(8L << 20, 110L << 20, false, true);
            RunContext? first = null;
            PickerTiming.Dispatch(message, now, () =>
            {
                PickerTiming.Dispatch(["--run-binding", "private-other"], now, () =>
                {
                    var nested = PickerTiming.Begin(new RunContext())!;
                    nested.Finish("hidden");
                    nested.Finish("render");
                });
                first = new RunContext();
                Require(new RunContext().Timing == null, "Two contexts claimed the same input.");
            });
            var timing = PickerTiming.Begin(first!)!;
            Require(first!.Timing == null, "Picker retained the trigger.");
            timing.Mark("hdrFirstFrame");
            timing.Layout(Stopwatch.GetTimestamp());
            timing.BeginShow();
            timing.Render();
            timing.EndShow();
            var bad = (string[])message.Clone();
            bad[6] = long.MaxValue.ToString();
            PickerTiming.Dispatch(bad, now, () => PickerTiming.Begin(new RunContext())!.Finish("cancelled"));
            var waiting = PickerTiming.Begin(first)!;
            waiting.Mark("hdrSessionCreated");
            Require(SpinWait.SpinUntil(() =>
            {
                try
                {
                    // 观察后台输出时允许追加与轮转，避免测试自己挡住同一批计时记录。
                    using var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
                    using var reader = new StreamReader(file);
                    return reader.ReadToEnd().Contains("result=waiting");
                }
                catch (IOException) { return false; }
            }, 5000), "Blocked capture produced no partial timing.");
            waiting.BeginShow();
            waiting.EndShow();
            waiting.Render();
        }
        finally { PickerTiming.Stop(); }
        var lines = File.ReadAllLines(path);
        Require(lines.Length == 6 && lines[1].Contains("source=ui result=hidden") &&
            lines[3].Contains("source=ui result=cancelled"), "Invalid message timing or duplicate completion.");
        Require(lines[2].Contains("source=hook result=render") && lines[2].Contains("inputAgeMs=8 attempt=2")
            && lines[2].Contains("match=4.00 queue=12.00 workerReady=14.00 ipc=20.00") &&
            lines[2].Contains("idleWsMiB=8->110") && lines[2].Contains("parallelLayoutMs=")
            && lines[2].Contains("renderInShow=True") && !lines[2].Contains("showReturn=")
            && Regex.IsMatch(lines[2], @"wsMiB=\d+->\d+ availMiB=\d+->\d+ faults=\d+"), lines[2]);
        Require(!lines.Any(s => s.Contains("private-")), "A binding name was logged.");
        Require(lines[4].Contains("hdrSessionCreated=") && lines[5].Contains("source=local result=render") &&
            lines[5].Contains("renderInShow=False") && lines[5].Contains("showReturn=") &&
            Regex.Match(lines[4], @"id=[0-9-]+").Value == Regex.Match(lines[5], @"id=[0-9-]+").Value,
            "Waiting and completed reports lost their shared identity.");
        File.WriteAllText(path, new string('a', 2 * 1024 * 1024));
        PickerTiming.Append(path, "next");
        Require(File.ReadAllText(path) == "next" && new FileInfo(path + ".1").Length == 2 * 1024 * 1024,
            "Timing log did not rotate.");
    }

    static void TestTraceWrites()
    {
        using var entered = new ManualResetEventSlim();
        using var release = new ManualResetEventSlim();
        var path = Path.Combine(_output, "trace-writer.log");
        var writer = new Core.Trace.LogWriter(batch =>
        {
            entered.Set();
            release.Wait();
            File.AppendAllText(path, batch);
        });
        try
        {
            Require(writer.Enqueue("first"), "Initial trace entry rejected.");
            Require(entered.Wait(TimeSpan.FromSeconds(5)), "Trace writer did not start.");
            var producer = Task.Run(() => Enumerable.Range(0, 1024)
                .Where(i => writer.Enqueue($"entry-{i}")).ToArray());
            Require(producer.Wait(TimeSpan.FromSeconds(2)), "Producer blocked behind the stalled writer.");
            int[] accepted = producer.Result;
            Require(accepted.Length is > 0 and < 1024, "Trace queue was not bounded.");
            Require(accepted.SequenceEqual(Enumerable.Range(0, accepted.Length)), "Accepted entries were not contiguous.");
            Require(!writer.Complete(TimeSpan.FromMilliseconds(25)), "Completion did not report a stalled writer.");
            Require(!writer.Enqueue("closed"), "Closed trace writer accepted an entry.");
            release.Set();
            Require(writer.Complete(TimeSpan.FromSeconds(5)), "Trace writer failed to drain.");
            var lines = File.ReadAllLines(path);
            Require(lines.All(line => Regex.IsMatch(line, @"^\[\d{2}:\d{2}:\d{2}\.\d{3}\] ")), "Trace timestamp format changed.");
            var messages = lines.Select(line => line[15..]);
            Require(messages.SequenceEqual(new[] { "first" }.Concat(accepted.Select(i => $"entry-{i}"))),
                "Trace entries were lost or reordered.");
        }
        finally
        {
            release.Set();
            writer.Complete(TimeSpan.FromSeconds(5));
        }

        int writes = 0;
        using var failed = new ManualResetEventSlim();
        var recoveringWriter = new Core.Trace.LogWriter(_ =>
        {
            if (++writes != 1) return;
            failed.Set();
            throw new IOException("Simulated trace failure.");
        });
        Require(recoveringWriter.Enqueue("will fail"), "First simulated write was rejected.");
        Require(failed.Wait(TimeSpan.FromSeconds(5)), "Simulated write did not start.");
        Require(recoveringWriter.Enqueue("later"), "Later simulated write was rejected.");
        Require(recoveringWriter.Complete(TimeSpan.FromSeconds(5)), "Trace worker stopped after write failure.");
        Require(writes == 2, "Worker failed to process later entries after a write failure.");

        using var gate = new ManualResetEventSlim();
        var stalled = new Core.Trace.LogWriter(_ => gate.Wait());
        var other = new Core.Trace.LogWriter(_ => { });
        try
        {
            stalled.Enqueue("blocked");
            other.Enqueue(() => throw new InvalidOperationException("Invalid diagnostic snapshot."));
            other.Enqueue("next");
            Require(!Core.Trace.LogWriter.CompleteAll(TimeSpan.FromMilliseconds(25), stalled, other),
                "Group completion did not honor the shared timeout.");
            Require(!other.Enqueue("closed") && other.Complete(TimeSpan.FromSeconds(2)),
                "One blocked writer prevented the other queue from draining.");
        }
        finally
        {
            gate.Set();
            Core.Trace.LogWriter.CompleteAll(TimeSpan.FromSeconds(2), stalled, other);
        }
    }
}

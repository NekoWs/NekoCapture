using System.IO;
using System.Text.RegularExpressions;

namespace NekoCapture.HeadlessTests;

static partial class Program
{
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
    }
}

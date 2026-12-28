using AITranslator.View.Models;
using System.Collections.Concurrent;
using System.Collections.Specialized;

internal static class BufferedLogSmoke
{
    private sealed class Scheduler
    {
        public readonly ConcurrentQueue<Action> Queue = new();
        private int posts;
        public int Posts => posts;
        public bool Post(Action action)
        {
            Interlocked.Increment(ref posts);
            Queue.Enqueue(action);
            return true;
        }
        public void DrainAll()
        {
            while (Queue.TryDequeue(out var action)) action();
        }
    }

    private static void Check(bool value, string message)
    {
        if (!value) throw new Exception("Buffered log: " + message);
    }

    public static void Run()
    {
        var scheduler = new Scheduler();
        var early = new BufferedLog();
        early.Write("before window");
        early.Start(scheduler.Post);
        scheduler.DrainAll();
        Check(early.Entries.Single().Text == "before window", "startup log retained");
        Check(BufferedLog.ShouldFollow(true, true, 1) && !BufferedLog.ShouldFollow(false, true, 1) &&
            !BufferedLog.ShouldFollow(true, false, 1) && !BufferedLog.ShouldFollow(true, true, 0),
            "follow requires visible tab/window, enabled and nonempty");
        scheduler = new Scheduler();
        var log = new BufferedLog(1000, 2_000_000, 128);
        int changed = 0, adds = 0, removes = 0, resets = 0;
        log.BatchUpdated += () => changed++;
        ((INotifyCollectionChanged)log.Entries).CollectionChanged += (_, e) =>
        {
            if (e.Action == NotifyCollectionChangedAction.Add) { Check(e.NewItems?.Count == 1, "single Add"); adds++; }
            if (e.Action == NotifyCollectionChangedAction.Remove) { Check(e.OldItems?.Count == 1, "single Remove"); removes++; }
            if (e.Action == NotifyCollectionChangedAction.Reset) resets++;
        };
        log.Write("before dispatcher");
        log.Start(scheduler.Post);
        for (int i = 2; i <= 10000; i++) log.Write("log " + i);
        Check(scheduler.Posts == 1 && scheduler.Queue.Count == 1 && log.Entries.Count == 0, "producer posts one callback without modifying WPF rows");
        scheduler.DrainAll();
        Check(log.Entries.Count == 1000 && log.Entries[0].Sequence == 9001 && log.Entries[^1].Sequence == 10000, "recent suffix of burst");
        Check(scheduler.Posts == 8 && changed == 8 && adds == 1000 && removes == 0 && resets == 0,
            "burst: 8 dispatcher posts and batch events, 1000 single adds, no reset");
        var retained = log.Entries[50];
        log.Write("same"); log.Write("same");
        scheduler.DrainAll();
        Check(ReferenceEquals(retained, log.Entries[48]) && !ReferenceEquals(log.Entries[^2], log.Entries[^1]), "retained selection identity, duplicate text distinct");
        Check(removes == 2 && adds == 1002 && changed == 9 && scheduler.Posts == 9, "incremental update plus one batch callback");
        Check(BufferedLog.CopyText(new[] { log.Entries[^1], retained, log.Entries[^2] }) ==
            string.Join(Environment.NewLine, retained.Text, "same", "same"), "copy ordered original text including duplicates");
        log.Write("pre-clear queued");
        log.Clear();
        Check(log.Entries.Count == 0 && resets == 1, "clear visible immediately");
        log.Write("after clear\r\nuntouched");
        scheduler.DrainAll();
        Check(log.Entries.Count == 1 && log.Entries[0].Text == "after clear\r\nuntouched", "no resurrection, multiline unmodified");
        log.Write("pre-close pending");
        log.Stop();
        log.Write("ignored after close");
        scheduler.DrainAll();
        Check(log.Entries.Count == 1 && log.Entries[0].Text.StartsWith("after clear"), "stopped pending callbacks do not publish");

        scheduler = new Scheduler();
        log = new BufferedLog(100, 12, 3);
        log.Start(scheduler.Post);
        log.Write("123456"); log.Write("abcdef"); log.Write("xyz");
        scheduler.DrainAll();
        Check(log.Entries.Select(e => e.Text).SequenceEqual(new[]{"abcdef", "xyz"}), "character budget retains suffix");
        log.Write(new string('字', 30)); scheduler.DrainAll();
        Check(log.Entries.Count == 1 && log.Entries[0].Text.Length == 30, "oversized single message untruncated");
        log.Write("end"); scheduler.DrainAll();
        Check(log.Entries.Count == 1 && log.Entries[0].Text == "end", "budget evicts oversized older message");

        scheduler = new Scheduler();
        log = new BufferedLog(200, 2_000_000, 24);
        log.Start(scheduler.Post);
        Parallel.For(0, 10000, i => log.Write("producer " + i));
        Check(scheduler.Posts == 1, "concurrent producer coalesces posted callback");
        // A write during a UI batch cannot be missed or wait on a UI callback.
        bool writeDuringDrain = false;
        log.BatchUpdated += () =>
        {
            if (writeDuringDrain) return;
            writeDuringDrain = true;
            var background = Task.Run(() => log.Write("during drain"));
            Check(background.Wait(TimeSpan.FromSeconds(3)), "no lock held across UI notifications");
        };
        scheduler.DrainAll();
        Check(log.Entries.Count == 200 && log.Entries[0].Sequence == 9802 && log.Entries[^1].Sequence == 10001,
            "concurrent suffix and producer during drain");
        Check(log.Entries.Zip(log.Entries.Skip(1)).All(pair => pair.First.Sequence + 1 == pair.Second.Sequence), "strict contiguous acquisition order");
        Check(log.Entries[^1].Text == "during drain", "no lost wake");
        // Dispatcher can refuse scheduling when shutting down, without a producer exception.
        var closed = new BufferedLog();
        closed.Start(_ => false);
        closed.Write("unavailable dispatcher"); closed.Write("ignored");
        Check(closed.Entries.Count == 0, "refused scheduler safe shutdown");
        Console.WriteLine("Buffered log smoke passed: 10000-message burst, 8 posts/batches vs 1000 single adds; concurrent producers, identity, copy, budget, clear and close.");
    }
}

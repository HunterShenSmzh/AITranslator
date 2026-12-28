using System.Collections.ObjectModel;

namespace AITranslator.View.Models;

/// <summary>A row's identity is independent of its text, including repeated log messages.</summary>
public sealed class LogEntry
{
    internal LogEntry(long sequence, string text) { Sequence = sequence; Text = text; }
    public long Sequence { get; }
    public string Text { get; }
}

/// <summary>
/// Recent in-memory messages. Producers only update the bounded ring under a short lock.
/// The asynchronous scheduler must run callbacks serially on the UI thread; Clear is called there too.
/// </summary>
internal sealed class BufferedLog
{
    public const int DefaultCapacity = 1000;
    public const int DefaultCharacterBudget = 2_000_000;
    private readonly int capacity, characterBudget, batchSize;
    private readonly object gate = new();
    private readonly Queue<LogEntry> recent = new();
    private readonly ObservableCollection<LogEntry> visible = new();
    private long nextSequence, revision, characters;
    private bool scheduled, stopped;
    private Func<Action, bool>? post;

    public BufferedLog(int capacity = DefaultCapacity, int characterBudget = DefaultCharacterBudget, int batchSize = 128)
    {
        if (capacity < 1 || characterBudget < 1 || batchSize < 1)
            throw new ArgumentOutOfRangeException(nameof(capacity));
        this.capacity = capacity;
        this.characterBudget = characterBudget;
        this.batchSize = batchSize;
        Entries = new ReadOnlyObservableCollection<LogEntry>(visible);
    }

    public ReadOnlyObservableCollection<LogEntry> Entries { get; }
    // At most once per drain, rather than once per collection notification.
    public event Action? BatchUpdated;

    public void Start(Func<Action, bool> scheduler)
    {
        bool submit;
        lock (gate)
        {
            if (stopped) return;
            if (post is not null) throw new InvalidOperationException("Log scheduler already started.");
            post = scheduler ?? throw new ArgumentNullException(nameof(scheduler));
            submit = recent.Count != 0;
            scheduled = submit;
        }
        if (submit) PostDrain();
    }

    public void Write(string text)
    {
        bool submit;
        lock (gate)
        {
            if (stopped) return;
            var row = new LogEntry(++nextSequence, text);
            recent.Enqueue(row);
            characters += text.Length;
            // Preserve each message verbatim, even if the latest message alone exceeds the budget.
            while (recent.Count > capacity || (recent.Count > 1 && characters > characterBudget))
                characters -= recent.Dequeue().Text.Length;
            revision++;
            submit = post is not null && !scheduled;
            if (submit) scheduled = true;
        }
        if (submit) PostDrain();
    }

    private void PostDrain()
    {
        Func<Action, bool>? scheduler;
        lock (gate) scheduler = stopped ? null : post;
        if (scheduler is not null && !scheduler(Drain)) Stop();
    }

    private void Drain()
    {
        LogEntry[] snapshot;
        long seen;
        lock (gate)
        {
            if (stopped) return;
            snapshot = recent.ToArray();
            seen = revision;
        }
        // Keep retained instances in place so ListBox selection and virtualization survive updates.
        // Use ordinary single-item Add/Remove notifications (WPF ListCollectionView rejects ranges).
        bool changed = false;
        while (visible.Count > 0 && (snapshot.Length == 0 || visible[0].Sequence < snapshot[0].Sequence))
        {
            visible.RemoveAt(0);
            changed = true;
        }
        long last = visible.Count == 0 ? 0 : visible[^1].Sequence;
        int added = 0;
        bool more = false;
        foreach (var row in snapshot)
        {
            if (row.Sequence <= last) continue;
            if (added >= batchSize) { more = true; break; }
            visible.Add(row);
            added++;
            changed = true;
        }
        if (changed) BatchUpdated?.Invoke();

        bool again;
        lock (gate)
        {
            again = !stopped && (more || seen != revision);
            scheduled = again;
        }
        if (again) PostDrain();
    }

    public void Clear()
    {
        lock (gate)
        {
            recent.Clear();
            characters = 0;
            revision++;
            // Keep an already-posted drain: it will read only post-clear messages.
        }
        visible.Clear();
    }

    public void Stop()
    {
        lock (gate)
        {
            stopped = true;
            scheduled = false;
            recent.Clear();
            characters = 0;
            post = null;
        }
    }

    public static bool ShouldFollow(bool visible, bool follow, int count) => visible && follow && count > 0;

    public static string CopyText(IEnumerable<LogEntry> selected) =>
        string.Join(Environment.NewLine, selected.OrderBy(row => row.Sequence).Select(row => row.Text));
}

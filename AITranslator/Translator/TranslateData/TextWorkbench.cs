using System.Collections.ObjectModel;
using System.Globalization;
using System.IO;
using AITranslator.Translator.Models;
using AITranslator.Translator.Persistent;
using Newtonsoft.Json;

namespace AITranslator.Translator.TranslateData;

public enum TextRowStatus { Pending, Translating, Retrying, Verified, NeedsReview }

public sealed record TextWorkbenchRow(string Key, int Ordinal, string Location, string Original,
    string? Translation, TextRowStatus Status)
{
    public string StatusText => Status switch
    {
        TextRowStatus.Translating => "翻译中", TextRowStatus.Retrying => "重试中",
        TextRowStatus.Verified => "已校验", TextRowStatus.NeedsReview => "待修正", _ => "待处理"
    };
}
public sealed record TextWorkbenchDelta(long Version, bool Reset, IReadOnlyList<TextWorkbenchRow> Rows);

// Worker-owned state, immutable row values and a bounded change journal. Readers never touch
// the translator's mutable dictionaries or persistence files during translation.
public sealed class TextWorkbench
{
    private const int JournalSize = 4096;
    private readonly object _gate = new();
    private readonly TextWorkbenchRow[] _rows;
    private readonly Dictionary<string, int> _indices;
    private readonly TextWorkbenchRow?[] _journal = new TextWorkbenchRow?[JournalSize];
    private readonly HashSet<string> _active = new(StringComparer.Ordinal);
    private long _version;
    public bool IsCleaned { get; }

    private TextWorkbench(bool cleaned, IEnumerable<TextWorkbenchRow> rows)
    {
        IsCleaned = cleaned;
        _rows = rows.ToArray();
        _indices = _rows.ToDictionary(row => row.Key, row => row.Ordinal, StringComparer.Ordinal);
    }

    public static string TxtKey(int index) => index.ToString(CultureInfo.InvariantCulture);

    public static TextWorkbench FromRows<TKey, TValue>(TranslateDataType type,
        IEnumerable<KeyValuePair<TKey, TValue>> cleaned, Dictionary<TKey, TValue> success,
        Dictionary<TKey, TValue> failed) where TKey : notnull
    {
        return new(true, cleaned.Select((pair, i) =>
        {
            string key = pair.Key is int index ? TxtKey(index) : pair.Key.ToString()!;
            string location = type switch
            {
                TranslateDataType.Txt => $"第 {(int)(object)pair.Key + 1} 行",
                TranslateDataType.Tpp => key.IndexOf("||", StringComparison.Ordinal) is int sep && sep >= 0
                    ? key[..sep] : key,
                _ => key
            };
            string? translated = null;
            TextRowStatus status = TextRowStatus.Pending;
            if (success.TryGetValue(pair.Key, out var ok)) { translated = ok?.ToString(); status = TextRowStatus.Verified; }
            else if (failed.TryGetValue(pair.Key, out var bad)) { translated = bad?.ToString(); status = TextRowStatus.NeedsReview; }
            return new TextWorkbenchRow(key, i, location, pair.Value?.ToString() ?? "", translated, status);
        }));
    }

    private static IEnumerable<KeyValuePair<int,string>> Indexed(List<string> rows) =>
        rows.Select((value, index) => new KeyValuePair<int,string>(index, value));

    public static TextWorkbench FromData(ITranslateData data) => data switch
    {
        TxtTranslateData txt when txt.List_Cleaned is { } cleaned =>
            FromRows(data.Type, Indexed(cleaned), txt.Dic_Successful!, txt.Dic_Failed!),
        KVTranslateData kv when kv.Dic_Cleaned is { } cleaned =>
            FromRows(data.Type, cleaned, kv.Dic_Successful!, kv.Dic_Failed!),
        TppTranslateData tpp when tpp.Dic_Cleaned is { } cleaned =>
            FromRows(data.Type, cleaned, tpp.Dic_Successful!, tpp.Dic_Failed!),
        _ => new(false, [])
    };

    // All mutations originate from the worker after checkpoint saves, or explicit queued retry.
    private void Update(string key, TextRowStatus status, string? translation)
    {
        if (!_indices.TryGetValue(key, out int i)) return;
        var row = _rows[i];
        if (row.Status == status && row.Translation == translation) return;
        var next = row with { Status = status, Translation = translation };
        _rows[i] = next;
        _journal[(int)(_version % JournalSize)] = next;
        _version++;
    }

    public void MarkActive(IEnumerable<string> keys, bool retrying)
    {
        lock (_gate)
        {
            var next = new HashSet<string>(keys, StringComparer.Ordinal);
            foreach (string key in _active)
                if (!next.Contains(key)) Update(key, TextRowStatus.Pending, null);
            _active.Clear();
            foreach (string key in next)
            {
                if (!_indices.TryGetValue(key, out int index)) continue;
                var status = _rows[index].Status;
                if (status is TextRowStatus.Verified or TextRowStatus.NeedsReview) continue;
                _active.Add(key);
                Update(key, retrying ? TextRowStatus.Retrying : TextRowStatus.Translating, null);
            }
        }
    }
    public void Commit(string key, bool verified, string? translation)
    {
        lock (_gate)
        {
            _active.Remove(key);
            Update(key, verified ? TextRowStatus.Verified : TextRowStatus.NeedsReview, translation);
        }
    }
    public void ClearActive() => MarkActive([], false);
    public void ClearFailures()
    {
        lock (_gate)
            foreach (var row in _rows)
                if (row.Status == TextRowStatus.NeedsReview) Update(row.Key, TextRowStatus.Pending, null);
    }
    public TextWorkbenchDelta ReadSince(long cursor)
    {
        lock (_gate)
        {
            if (cursor < 0 || cursor > _version || _version - cursor > JournalSize)
                return new(_version, true, _rows.ToArray());
            if (cursor == _version) return new(_version, false, Array.Empty<TextWorkbenchRow>());
            // Coalesce repeated changes to a row between UI ticks. Work proportional to changed
            // entries, not total rows, except an explicit initial load or journal overrun.
            var changes = new Dictionary<string, TextWorkbenchRow>(StringComparer.Ordinal);
            for (long v = cursor; v < _version; v++)
            {
                var row = _journal[(int)(v % JournalSize)]!;
                changes[row.Key] = row;
            }
            return new(_version, false, changes.Values.ToArray());
        }
    }

    // Checkpoints are read only while inactive. Never invoke a persister that promotes _bak.
    public static TextWorkbench ReadSaved(string folder, string fileName, TranslateDataType type)
    {
        string PathFor(GenerateFileType part) => PublicParams.GetFileName(folder, fileName, type, part);
        static bool ExistsPrimary(string path)
        {
            if (File.Exists(path)) return true;
            string backup = Path.Combine(Path.GetDirectoryName(path)!,
                Path.GetFileNameWithoutExtension(path) + "_bak" + Path.GetExtension(path));
            if (File.Exists(backup)) throw new IOException("Checkpoint primary unavailable.");
            return false;
        }
        T Read<T>(GenerateFileType part) where T : new() => ExistsPrimary(PathFor(part))
            ? JsonConvert.DeserializeObject<T>(File.ReadAllText(PathFor(part))) ?? throw new IOException("Empty checkpoint.")
            : new T();
        if (!ExistsPrimary(PathFor(GenerateFileType.Cleaned))) return new(false, []);
        switch (type)
        {
            case TranslateDataType.Txt:
                return FromRows(type, Indexed(TxtPersister.ReadOnly(PathFor(GenerateFileType.Cleaned))),
                    Read<Dictionary<int,string>>(GenerateFileType.Successful), Read<Dictionary<int,string>>(GenerateFileType.Failed));
            case TranslateDataType.KV:
                Dictionary<string, string> Kv(GenerateFileType part) => ExistsPrimary(PathFor(part))
                    ? KVSourceJson.ReadText(PathFor(part)) : new();
                return FromRows(type, Kv(GenerateFileType.Cleaned), Kv(GenerateFileType.Successful), Kv(GenerateFileType.Failed));
            case TranslateDataType.Tpp:
                Dictionary<string,string?> Csv(GenerateFileType part) => Read<Dictionary<string,Dictionary<string,string?>>>(part).ToMergeDic();
                return FromRows(type, Csv(GenerateFileType.Cleaned), Csv(GenerateFileType.Successful), Csv(GenerateFileType.Failed));
            default: throw new ArgumentException("Unsupported workbench format.", nameof(type));
        }
    }
}

// Shared headless-testable view projection: filter changes can rebuild once; ordinary row
// updates perform a keyed lookup and binary search in the visible ordered collection.
public sealed class TextWorkbenchProjection
{
    private readonly Dictionary<string, TextWorkbenchRow> _all = new(StringComparer.Ordinal);
    public ObservableCollection<TextWorkbenchRow> Visible { get; private set; } = new();
    public int Filter { get; private set; }
    public int LastVisited { get; private set; }
    public int Rebuilds { get; private set; }

    private bool Matches(TextWorkbenchRow row) => Filter switch
    {
        1 => row.Status == TextRowStatus.NeedsReview,
        2 => row.Status is TextRowStatus.Pending or TextRowStatus.Translating or TextRowStatus.Retrying,
        3 => row.Status == TextRowStatus.Verified,
        _ => true
    };
    private void Rebuild()
    {
        Visible = new(_all.Values.Where(Matches).OrderBy(row => row.Ordinal));
        Rebuilds++;
    }
    public void SetFilter(int filter) { Filter = filter; Rebuild(); }
    public TextWorkbenchRow? FindVisible(string? key) =>
        key is not null && _all.TryGetValue(key, out var row) && Matches(row) ? row : null;
    private int Position(int ordinal)
    {
        int lo = 0, hi = Visible.Count;
        while (lo < hi)
        {
            int mid = lo + (hi - lo) / 2;
            if (Visible[mid].Ordinal < ordinal) lo = mid + 1; else hi = mid;
        }
        return lo;
    }
    public void Apply(TextWorkbenchDelta delta)
    {
        LastVisited = delta.Rows.Count;
        if (delta.Reset)
        {
            _all.Clear();
            foreach (var row in delta.Rows) _all[row.Key] = row;
            Rebuild();
            return;
        }
        foreach (var row in delta.Rows)
        {
            _all.TryGetValue(row.Key, out var old);
            _all[row.Key] = row;
            bool before = old is not null && Matches(old), after = Matches(row);
            if (!before && !after) continue;
            int position = Position(row.Ordinal);
            if (before && after) { if (old != row) Visible[position] = row; }
            else if (before) Visible.RemoveAt(position);
            else Visible.Insert(position, row);
        }
    }
}

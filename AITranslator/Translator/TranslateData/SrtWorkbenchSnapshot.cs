using System.IO;
using AITranslator.Translator.Models;
using AITranslator.Translator.Persistent;

namespace AITranslator.Translator.TranslateData;

public enum SrtCueStatus { Pending, Translating, Retrying, Verified, NeedsReview, Filtered }

public sealed record SrtWorkbenchRow(int Id, string Time, string Original, string Translation, SrtCueStatus Status)
{
    public string StatusText => Status switch
    {
        SrtCueStatus.Pending => "待翻译",
        SrtCueStatus.Translating => "翻译中",
        SrtCueStatus.Retrying => "重试中",
        SrtCueStatus.Verified => "已校验",
        SrtCueStatus.NeedsReview => "待修正",
        SrtCueStatus.Filtered => "已过滤",
        _ => ""
    };
}

/// <summary>Read-only copy published by the translation worker, never reads its live dictionaries from the UI.</summary>
public sealed record SrtWorkbenchSnapshot(
    IReadOnlyList<SrtWorkbenchRow> Rows, int SourceCount, int EligibleCount,
    int VerifiedCount, int FailedCount, int FilteredCount, bool IsCleaned,
    bool PreservesIds, bool Exported)
{
    public int PendingCount => EligibleCount - VerifiedCount - FailedCount;
    public double ProcessedPercent => EligibleCount == 0 ? (IsCleaned ? 100 : 0)
        : 100.0 * (VerifiedCount + FailedCount) / EligibleCount;
    public double VerifiedPercent => EligibleCount == 0 ? 0 : 100.0 * VerifiedCount / EligibleCount;

    public SrtWorkbenchSnapshot WithoutActive() => this with
    {
        Rows = Array.AsReadOnly(Rows.Select(row => row.Status is SrtCueStatus.Translating or SrtCueStatus.Retrying
            ? row with { Status = SrtCueStatus.Pending } : row).ToArray())
    };

    public SrtWorkbenchSnapshot ForRetry() => this with
    {
        FailedCount = 0, Exported = false,
        Rows = Array.AsReadOnly(Rows.Select(row => row.Status == SrtCueStatus.NeedsReview
            ? row with { Status = SrtCueStatus.Pending, Translation = "" } : row).ToArray())
    };

    // Call only when the worker is not active. This reads primary saved files and never invokes backup recovery.
    public static SrtWorkbenchSnapshot ReadSaved(string folder, string fileName, bool preservesIds, bool completed)
    {
        string PathFor(GenerateFileType type) => PublicParams.GetFileName(folder, fileName, TranslateDataType.Srt, type);
        Dictionary<int, SrtData>? Read(GenerateFileType type) => File.Exists(PathFor(type))
            ? SrtPersister.ReadOnly(PathFor(type)) : null;
        var source = SrtPersister.ReadOnly(PathFor(GenerateFileType.Source));
        return Capture(source, Read(GenerateFileType.Cleaned), Read(GenerateFileType.Successful) ?? new(),
            Read(GenerateFileType.Failed) ?? new(), preservesIds, completed && File.Exists(PathFor(GenerateFileType.Merged)));
    }

    public static SrtWorkbenchSnapshot Capture(
        IReadOnlyDictionary<int, SrtData> source,
        IReadOnlyDictionary<int, SrtData>? cleaned,
        IReadOnlyDictionary<int, SrtData> successful,
        IReadOnlyDictionary<int, SrtData> failed,
        bool preservesIds, bool exported = false, int? activeId = null, bool retrying = false)
    {
        // Older tasks renumbered the cleaned cues. Never join those by original numeric ID.
        var rowSource = cleaned is null || preservesIds ? source : cleaned;
        var rows = new List<SrtWorkbenchRow>(rowSource.Count);
        int verified = 0, failures = 0, eligible = 0;
        foreach (var (id, cue) in rowSource.OrderBy(x => x.Key))
        {
            bool included = cleaned is null || cleaned.ContainsKey(id);
            if (included) eligible++;
            var status = included ? SrtCueStatus.Pending : SrtCueStatus.Filtered;
            string translation = "";
            if (included && cleaned is not null)
            {
                if (successful.TryGetValue(id, out var success))
                {
                    status = SrtCueStatus.Verified;
                    translation = success.Text;
                    verified++;
                }
                else if (activeId == id)
                    status = retrying ? SrtCueStatus.Retrying : SrtCueStatus.Translating;
                else if (failed.TryGetValue(id, out var failure))
                {
                    status = SrtCueStatus.NeedsReview;
                    translation = failure.Text;
                    failures++;
                }
            }
            rows.Add(new(id, cue.Time, cue.Text, translation, status));
        }
        return new(rows.AsReadOnly(), source.Count, eligible, verified, failures,
            cleaned is null ? 0 : source.Count - cleaned.Count, cleaned is not null, preservesIds, exported);
    }
}

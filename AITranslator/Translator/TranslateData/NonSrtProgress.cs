using System.IO;
using AITranslator.Translator.Models;
using AITranslator.Translator.Persistent;
using Newtonsoft.Json;

namespace AITranslator.Translator.TranslateData;

/// <summary>Small immutable summary, independent of the UI and the worker's mutable row dictionaries.</summary>
public sealed record NonSrtProgress(bool IsCleaned, int Eligible, int Verified, int Failed, bool Exported = false, bool Retrying = false)
{
    public int Pending => Eligible - Verified - Failed;
    public double ProcessedPercent => !IsCleaned ? 0 : Eligible == 0 ? 100 : 100.0 * (Verified + Failed) / Eligible;
    public string StatusText => !IsCleaned ? "清理完成后显示进度" : Eligible == 0 ? "没有待翻译内容" :
        $"已处理 {Verified + Failed}/{Eligible} · 已校验 {Verified} · 待修正 {Failed} · 待处理 {Pending}" +
        (Exported ? " · 已导出" : Retrying ? " · 重试中" : "");
    // Task cards emphasize validated output, not the total number of attempts.
    public bool HasFailures => Failed > 0;
    public double VerifiedPercent => !IsCleaned || Eligible == 0 ? 0 : 100.0 * Verified / Eligible;
    public string CardHeadline => !IsCleaned ? "清理完成后显示进度" : Eligible == 0 ? "没有待翻译内容" :
        (HasFailures ? $"待修正 {Failed} 条 · " : "") + $"已校验 {Verified}/{Eligible}";
    public string CardDetails => (IsCleaned && Eligible != 0
        ? $"已处理 {Verified + Failed}/{Eligible} · 待处理 {Pending} · " : "") +
        (Exported ? "已导出" : "尚未导出") + (Retrying ? " · 重试中" : "");
    public NonSrtProgress ForRetry() => this with { Failed = 0, Exported = false, Retrying = false };

    public static NonSrtProgress Capture<TKey, TValue>(int total, Func<TKey, bool> eligible,
        Dictionary<TKey, TValue> successful, Dictionary<TKey, TValue> failed, bool exported = false) where TKey : notnull
    {
        // Iterate only result keys, without copying/sorting rows or storing translated strings.
        int verified = 0, failures = 0;
        foreach (var key in successful.Keys)
            if (eligible(key)) verified++;
        foreach (var key in failed.Keys)
            if (eligible(key) && !successful.ContainsKey(key)) failures++;
        return new(true, total, verified, failures, exported);
    }

    public static NonSrtProgress FromData(ITranslateData data, bool exported = false) => data switch
    {
        KVTranslateData kv when kv.Dic_Cleaned is { } cleaned =>
            Capture(cleaned.Count, cleaned.ContainsKey, kv.Dic_Successful!, kv.Dic_Failed!, exported),
        TppTranslateData csv when csv.Dic_Cleaned is { } cleaned =>
            Capture(cleaned.Count, cleaned.ContainsKey, csv.Dic_Successful!, csv.Dic_Failed!, exported),
        TxtTranslateData txt when txt.List_Cleaned is { } cleaned =>
            Capture(cleaned.Count, (int key) => key >= 0 && key < cleaned.Count,
                txt.Dic_Successful!, txt.Dic_Failed!, exported),
        _ => new(false, 0, 0, 0)
    };

    // Read only once on task load/retry, not during translation or while files are changing.
    // Primary files only: a UI summary must never trigger recovery or delete a backup.
    public static NonSrtProgress ReadSaved(string folder, string fileName, TranslateDataType type, bool completed)
    {
        string PathFor(GenerateFileType part) => PublicParams.GetFileName(folder, fileName, type, part);
        if (!File.Exists(PathFor(GenerateFileType.Cleaned))) return new(false, 0, 0, 0);
        T Read<T>(GenerateFileType part) where T : new() => File.Exists(PathFor(part))
            ? JsonConvert.DeserializeObject<T>(File.ReadAllText(PathFor(part))) ?? new T() : new T();
        bool exported = completed && (type == TranslateDataType.Tpp
            ? Directory.Exists(PathFor(GenerateFileType.Merged)) : File.Exists(PathFor(GenerateFileType.Merged)));
        switch (type)
        {
            case TranslateDataType.KV:
                Dictionary<string, string> Kv(GenerateFileType part) => File.Exists(PathFor(part))
                    ? KVSourceJson.ReadText(PathFor(part)) : new();
                var kv = Kv(GenerateFileType.Cleaned);
                return Capture(kv.Count, kv.ContainsKey, Kv(GenerateFileType.Successful), Kv(GenerateFileType.Failed), exported);
            case TranslateDataType.Tpp:
                Dictionary<string, string?> Csv(GenerateFileType part) =>
                    Read<Dictionary<string, Dictionary<string, string?>>>(part).ToMergeDic();
                var csv = Csv(GenerateFileType.Cleaned);
                return Capture(csv.Count, csv.ContainsKey, Csv(GenerateFileType.Successful), Csv(GenerateFileType.Failed), exported);
            case TranslateDataType.Txt:
                int count = TxtPersister.ReadOnly(PathFor(GenerateFileType.Cleaned)).Count;
                return Capture(count, (int key) => key >= 0 && key < count, Read<Dictionary<int, string>>(GenerateFileType.Successful),
                    Read<Dictionary<int, string>>(GenerateFileType.Failed), exported);
            default: throw new ArgumentException("Not a non-SRT translation format.", nameof(type));
        }
    }
}

using AITranslator.Translator.Persistent;
using System;

namespace AITranslator.Translator.Models;

// Null means inherit; zero is a valid explicit value. Immutable values can be
// shared between the saved task and a dialog without leaking draft edits.
public sealed record RequestStageOverrides(double? Temperature = null, uint? MaxTokens = null, double? TopP = null)
{
    internal void Apply(ConfigSave_TranslatePrams target)
    {
        if (Temperature is double t && double.IsFinite(t) && t >= 0 && t <= 2) target.Temperature = t;
        if (MaxTokens is uint m && m >= 1 && m <= 8192) target.MaxTokens = m;
        if (TopP is double p && double.IsFinite(p) && p >= 0 && p <= 1) target.TopP = p;
    }
}

public sealed record TaskRequestOverrides(RequestStageOverrides? Single = null, RequestStageOverrides? Batch = null,
    RequestStageOverrides? Retry = null, int? HistoryCount = null, TaskPromptOverride? Prompt = null)
{
    // Called only when constructing a translator, not when queuing or editing.
    public static ConfigSave_DefaultTemplate LoadForRun(string path, TaskRequestOverrides? overrides)
    {
        var snapshot = JsonPersister.Load<ConfigSave_DefaultTemplate>(path);
        if (overrides is null) return snapshot;
        overrides.Prompt?.Apply(snapshot);
        overrides.Single?.Apply(snapshot.TranslatePrams_FirstSingle);
        overrides.Batch?.Apply(snapshot.TranslatePrams_FirstMult);
        overrides.Retry?.Apply(snapshot.TranslatePrams_Retry);
        if (overrides.HistoryCount is int h && h >= 0 && h <= 50) snapshot.HistoryCount = h;
        return snapshot;
    }
}

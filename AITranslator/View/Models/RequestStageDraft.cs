using AITranslator.Translator.Models;
using CommunityToolkit.Mvvm.ComponentModel;
using System.Globalization;

namespace AITranslator.View.Models;

// Text keeps incomplete edits (including a decimal point) in the draft;
// a blank means inherit and validation happens only on confirmation.
public partial class RequestStageDraft : ObservableObject
{
    public string Name { get; }
    [ObservableProperty] private string temperature = "";
    [ObservableProperty] private string maxTokens = "";
    [ObservableProperty] private string topP = "";
    [ObservableProperty] private string templateTemperature = "—";
    [ObservableProperty] private string templateMaxTokens = "—";
    [ObservableProperty] private string templateTopP = "—";

    public RequestStageDraft(string name) => Name = name;
    internal void Read(RequestStageOverrides? value)
    {
        Temperature = Format(value?.Temperature);
        MaxTokens = Format(value?.MaxTokens);
        TopP = Format(value?.TopP);
    }
    internal void Preview(ConfigSave_TranslatePrams? value)
    {
        TemplateTemperature = Format(value?.Temperature, "—");
        TemplateMaxTokens = Format(value?.MaxTokens, "—");
        TemplateTopP = Format(value?.TopP, "—");
    }
    internal bool TryBuild(out RequestStageOverrides? value, out string error)
    {
        value = null;
        error = "";
        double? t = null, p = null;
        uint? m = null;
        if (!string.IsNullOrWhiteSpace(Temperature))
        {
            if (!TryDouble(Temperature, 2, out var n)) { error = $"{Name}：温度应为 0–2"; return false; }
            t = n;
        }
        if (!string.IsNullOrWhiteSpace(MaxTokens))
        {
            if (!uint.TryParse(MaxTokens, NumberStyles.Integer, CultureInfo.InvariantCulture, out var n) || n is < 1 or > 8192)
            { error = $"{Name}：最大输出应为 1–8192"; return false; }
            m = n;
        }
        if (!string.IsNullOrWhiteSpace(TopP))
        {
            if (!TryDouble(TopP, 1, out var n)) { error = $"{Name}：Top P 应为 0–1"; return false; }
            p = n;
        }
        if (t is not null || m is not null || p is not null) value = new(t, m, p);
        return true;
    }
    private static bool TryDouble(string raw, double max, out double value) =>
        double.TryParse(raw, NumberStyles.Float, CultureInfo.InvariantCulture, out value) &&
        double.IsFinite(value) && value >= 0 && value <= max;
    internal static string Format<T>(T? value, string empty = "") where T : struct, IFormattable =>
        value?.ToString(null, CultureInfo.InvariantCulture) ?? empty;
}

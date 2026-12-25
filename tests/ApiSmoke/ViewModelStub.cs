using System.Collections.ObjectModel;
using AITranslator.Translator.Models;
using AITranslator.Translator.TranslateData;
using AITranslator.Translator.Communicator;

namespace AITranslator.View.Models;

internal static class ViewModelManager
{
    public static void WriteLine(string message) { }
    public static HeadlessViewModel ViewModel { get; } = new();
}
internal sealed class HeadlessViewModel
{
    public object Communicator { get; } = new();
    public HeadlessSettings SetView_ViewModel { get; } = new();
    public List<TemplateDirectory> TemplateDics { get; } = new();
}
internal sealed class HeadlessSettings
{
    public bool TranslateFailedAgain { get; set; }
    public int TranslateFailedTimes { get; set; }
}
public enum TemplateType { Instruct, TemplateConfig, Communicator, Replace, Prompt, Clean, Verification }
public enum TaskState { Initialized, Cleaning, WaitTranslate, Translating, WaitPause, Pause, WaitMerge, Merging, Completed }

public sealed class TranslationTask
{
    public string DicName { get; init; } = "";
    public string FileName { get; init; } = "";
    public TranslateDataType TranslateType { get; init; }
    public ConfigSave_DefaultTemplate TemplateConfigParams { get; set; } = new();
    public List<KeyValueStr> Replaces { get; } = new();
    public bool PreserveSrtIds { get; init; }
    public bool StructuredSrt { get; set; }
    public Template? TemplateConfig { get; set; }
    public TaskRequestOverrides? RequestOverrides { get; set; }
    public TaskState State { get; set; }
    public double Progress { get; set; }
    public NonSrtProgress? ProgressSummary { get; set; }
    public double Speed { get; set; }
    internal SrtWorkbenchSnapshot? Snapshot { get; private set; }
    internal void SetSrtSnapshot(SrtWorkbenchSnapshot value) => Snapshot = value;
    public TextWorkbench? TextWorkbench { get; private set; }
    internal void SetTextWorkbench(TextWorkbench? value) => TextWorkbench = value;
    public void SaveConfig(TaskState state) { }
    public void SaveConfig() { }
}

// UI-only template types used by the real settings model.
public sealed class Template { public string Name { get; set; } = ""; }
public sealed class TemplateDirectory
{
    public string Name { get; set; } = "";
    public ObservableCollection<Template> PromptTemplate { get; } = new();
    public ObservableCollection<Template> ReplaceTemplate { get; } = new();
    public ObservableCollection<Template> VerificationTemplate { get; } = new();
    public ObservableCollection<Template> CleanTemplate { get; } = new();
}
public sealed class ViewModel_DefaultTemplate
{
    public int HistoryCount { get; set; }
    public TemplateDirectory? TemplateDic { get; set; }
    public Template? PromptTemplate { get; set; }
    public Template? ReplaceTemplate { get; set; }
    public Template? VerificationTemplate { get; set; }
    public Template? CleanTemplate { get; set; }
    public ViewModel_TranslatePrams TranslatePrams_FirstMult { get; } = new();
    public ViewModel_TranslatePrams TranslatePrams_FirstSingle { get; } = new();
    public ViewModel_TranslatePrams TranslatePrams_Retry { get; } = new();
}
public sealed class ViewModel_TranslatePrams
{
    public uint MaxTokens { get; set; }
    public double Temperature { get; set; }
    public double FrequencyPenalty { get; set; }
    public double PresencePenalty { get; set; }
    public double TopP { get; set; }
    public ObservableCollection<string> Stops { get; set; } = new();
}

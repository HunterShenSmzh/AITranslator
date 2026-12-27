using AITranslator.Exceptions;
using AITranslator.View.Models;
using Newtonsoft.Json;
using System.IO;

namespace AITranslator.Translator.Models;

// The prompt name is scoped to the folder it was selected from. A shared
// template may change folders between queueing a task and starting its worker.
public sealed record TaskPromptOverride(string Folder, string Name)
{
    internal static bool IsName(string? name) =>
        !string.IsNullOrWhiteSpace(name) && name != "." && name != ".." &&
        name.IndexOfAny(['/', '\\', ':', '*', '?', '"', '<', '>', '|', '\0']) < 0;

    internal static bool IsSelectableName(string? name) =>
        IsName(name) && !name!.EndsWith("_bak", StringComparison.OrdinalIgnoreCase);

    internal string? ErrorFor(ConfigSave_DefaultTemplate? template)
    {
        if (template?.TemplateDic != Folder)
            return "提示词所属模板文件夹已变更，请重新选择提示词或恢复继承。";
        if (!IsName(Folder) || !IsSelectableName(Name) ||
            !File.Exists(PublicParams.GetTemplateFilePath(Folder, TemplateType.Prompt, Name)))
            return "本任务的提示词模板不存在，请重新选择或恢复继承。";
        return null;
    }

    internal void Apply(ConfigSave_DefaultTemplate template)
    {
        if (ErrorFor(template) is { } error) throw new KnownException(error);
        template.PromptTemplate = Name;
    }

    internal static ExampleDialogue[] ReadPreview(string folder, string name)
    {
        if (!IsName(folder) || !IsName(name)) throw new IOException("无效的提示词模板名称。");
        // No backup recovery or writes during preview.
        var entries = JsonConvert.DeserializeObject<ExampleDialogue[]>(
            File.ReadAllText(PublicParams.GetTemplateFilePath(folder, TemplateType.Prompt, name)));
        if (entries is null || entries.Length == 0)
            throw new JsonSerializationException("提示词模板内容为空。");
        return entries;
    }
}

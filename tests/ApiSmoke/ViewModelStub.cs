namespace AITranslator.View.Models;

internal static class ViewModelManager
{
    public static void WriteLine(string message) => throw new InvalidOperationException("Use the test logging callback.");
}

public enum TemplateType { Instruct, TemplateConfig, Communicator, Replace, Prompt, Clean, Verification }
public enum TaskState { Initialized, Pause }

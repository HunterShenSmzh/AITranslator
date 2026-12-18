using AITranslator.Exceptions;
using AITranslator.View.Models;

namespace AITranslator.Translator.Communicator;

internal static class CommunicatorFactory
{
    internal static readonly ManagedLlamaServer LocalServer = new();

    internal static ICommunicator Create(ViewModel_Communicator vm) => vm.CommunicatorType switch
    {
        CommunicatorType.LLama => new LLamaCommunicator(),
        CommunicatorType.OpenAI => new OpenAICommunicator(vm.ServerURL, vm.ApiKey, vm.Model, vm.ExpendedParams),
        CommunicatorType.LlamaServer => LocalServer.Connect(),
        _ => throw ExceptionThrower.InvalidCommunicator
    };
}

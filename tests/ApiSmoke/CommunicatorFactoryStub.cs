namespace AITranslator.Translator.Communicator;

internal static class CommunicatorFactory
{
    internal static ICommunicator? Next { get; set; }
    internal static ICommunicator Create(object _) => Next ?? throw new InvalidOperationException("Supply a mock communicator.");
}

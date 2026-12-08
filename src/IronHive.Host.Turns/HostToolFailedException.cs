namespace IronHive.Host.Server;

/// <summary>
/// Marks a tool result the client reported as failed, so providers with an error flag set it; the text the model reads is
/// the result itself.
/// </summary>
internal sealed class HostToolFailedException(string message) : Exception(message);

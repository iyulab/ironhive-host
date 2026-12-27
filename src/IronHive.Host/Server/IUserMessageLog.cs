namespace IronHive.Host.Server;

/// <summary>
/// Hears what becomes of each <see cref="Protocol.UserMessageRequest"/> that carries an id, so a message that was still waiting
/// when the process was killed can be found afterwards (<see cref="Session.SessionTurnRecorder"/> writes it to the session). A
/// failure here is logged and the message is processed all the same.
/// </summary>
public interface IUserMessageLog
{
    /// <summary>The message was taken from the input; called before the client is told so.</summary>
    /// <param name="id">The message's id, as sent.</param>
    /// <param name="content">The message's text, as sent.</param>
    /// <param name="acceptedAt">When the server took it.</param>
    /// <param name="cancellationToken">Cancels the write.</param>
    Task AcceptedAsync(string id, string content, DateTimeOffset acceptedAt, CancellationToken cancellationToken);

    /// <summary>The message's turn begins; called before any event of that turn.</summary>
    /// <param name="id">The message's id, as sent.</param>
    /// <param name="cancellationToken">Cancels the write.</param>
    Task StartedAsync(string id, CancellationToken cancellationToken);
}

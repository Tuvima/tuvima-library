namespace MediaEngine.Application.Networking;

/// <summary>Asks the secure connection on this computer whether it answers with the stored certificate.</summary>
public interface ISecureConnectionProbe
{
    /// <summary>True when something on this computer answers a secure handshake on <paramref name="port"/> with <paramref name="expectedThumbprint"/>.</summary>
    Task<bool> AnswersWithAsync(int port, string expectedThumbprint, CancellationToken ct);
}

/// <summary>Whether a port can be listened on from this computer right now.</summary>
public interface ILocalPortChecker
{
    bool IsFree(int port);
}

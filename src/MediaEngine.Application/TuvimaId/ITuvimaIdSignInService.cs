using MediaEngine.Contracts.TuvimaId;

namespace MediaEngine.Application.TuvimaId;

public interface ITuvimaIdSignInService
{
    /// <summary>True when Tuvima ID is configured. No call is made.</summary>
    bool IsAvailable { get; }

    /// <summary>
    /// Whether this identity is one the server may take as Tuvima ID's: the feature is configured, this server is linked, and the issuer is Tuvima
    /// ID's own. Nothing is sent to Tuvima.
    /// </summary>
    Task<bool> AcceptsIdentityAsync(string provider, string issuer, CancellationToken ct = default);

    /// <summary>Starts a sign-in: a pushed, signed request, and the address to send the browser to (contract 4.1).</summary>
    Task<BeginTuvimaIdSignInResponse> BeginAsync(TuvimaIdSignInStart start, CancellationToken ct = default);

    /// <summary>Finishes a sign-in from what the callback received: checks state, exchanges the code, checks the ID token completely (contract 4.2).</summary>
    Task<TuvimaIdSignInCompletion> CompleteAsync(string state, string? code, string? error, string browserBinding, CancellationToken ct = default);
}

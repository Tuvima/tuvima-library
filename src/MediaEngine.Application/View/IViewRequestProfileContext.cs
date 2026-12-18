using MediaEngine.Domain.Authorization;

namespace MediaEngine.Application.View;

public interface IViewRequestProfileContext
{
    ValueTask<RequestAuthority> ResolveAuthorityAsync(CancellationToken ct = default);

    /// <summary>Non-interactive contexts default to SDR.</summary>
    ValueTask<bool> AllowsHdrAsync(CancellationToken ct) => ValueTask.FromResult(false);
}

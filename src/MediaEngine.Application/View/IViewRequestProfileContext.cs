using MediaEngine.Domain.Authorization;

namespace MediaEngine.Application.View;

public interface IViewRequestProfileContext
{
    ValueTask<RequestAuthority> ResolveAuthorityAsync(CancellationToken ct = default);
}

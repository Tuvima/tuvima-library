using MediaEngine.Domain.Authorization;

namespace MediaEngine.Api.Services.View;

public interface IViewRequestProfileContext
{
    ValueTask<RequestAuthority> ResolveAuthorityAsync(CancellationToken ct = default);
}

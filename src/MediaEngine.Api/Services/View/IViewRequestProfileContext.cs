using MediaEngine.Api.Security;
using MediaEngine.Application.Playback;
using MediaEngine.Application.View;
using MediaEngine.Domain.Authorization;
using Microsoft.AspNetCore.Http;

namespace MediaEngine.Api.Services.View;

/// <summary>
/// Resolves View identity only through the common authenticated request authority.
/// Query-string, route, and browser-selected profile identifiers are never authority.
/// </summary>
public sealed class HttpViewRequestProfileContext : IViewRequestProfileContext
{
    private readonly IHttpContextAccessor accessor;
    private readonly IRequestAuthorityResolver authorityResolver;

    private readonly VideoOptionsService? videoOptions;

    public HttpViewRequestProfileContext(IHttpContextAccessor accessor, IRequestAuthorityResolver authorityResolver,
        VideoOptionsService videoOptions) : this(accessor, authorityResolver)
    {
        this.videoOptions = videoOptions;
    }

    public async ValueTask<bool> AllowsHdrAsync(CancellationToken ct)
    {
        var authority = await ResolveAuthorityAsync(ct);
        return videoOptions is not null && authority.IsAuthenticated && authority.ActiveProfileId is Guid id && id != Guid.Empty
            && (await videoOptions.ResolveChoicesAsync(id, null, ct)).AllowHdr;
    }

    public HttpViewRequestProfileContext(IHttpContextAccessor accessor, IRequestAuthorityResolver authorityResolver)
    {
        this.accessor = accessor;
        this.authorityResolver = authorityResolver;
    }

    public ValueTask<RequestAuthority> ResolveAuthorityAsync(CancellationToken ct = default)
    {
        var context = accessor.HttpContext;
        if (context is null)
        {
            return ValueTask.FromResult(new RequestAuthority(PrincipalKind.Anonymous, false));
        }

        return authorityResolver.ResolveAsync(context, ct);
    }

}


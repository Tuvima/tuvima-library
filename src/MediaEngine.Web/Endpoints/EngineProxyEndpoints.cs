using MediaEngine.Web.Services.Integration;

namespace MediaEngine.Web.Endpoints;

/// <summary>
/// The Dashboard-origin routes that pass Engine bytes to the browser (media streams, extras, subtitles, scrub previews,
/// bookmark frames, text tracks, activity artwork and exports, adaptive video, artwork). Each asks the Engine as the signed-in
/// person and copies only the range and cache headers. Moved out of <c>Program.cs</c> without changing a route.
/// </summary>
public static class EngineProxyEndpoints
{
    public static WebApplication MapEngineProxyRoutes(this WebApplication app)
    {
        app.MapGet("/engine-reader-copy/{assetId:guid}/file.{format}", async (
            Guid assetId, string format, HttpContext ctx, IHttpClientFactory factory, CancellationToken ct) =>
        {
            ctx.Response.Headers.CacheControl = "private, no-store";
            if (format is not ("epub" or "pdf"))
            {
                return Results.NotFound();
            }
            // The Engine checks the viewer and the actual extension again. Never accept an OPDS URL
            // or credentials from the browser, or render a publication in the Dashboard's origin.
            using var request = new HttpRequestMessage(HttpMethod.Get, $"{EngineBookProxyPath.ToEnginePath(assetId)}.{format}");
            using var response = await factory.CreateClient("EngineApi").SendAsync(request, HttpCompletionOption.ResponseHeadersRead, ct);
            var type = format == "epub" ? "application/epub+zip" : "application/pdf";
            if (response.StatusCode != System.Net.HttpStatusCode.OK || response.Content.Headers.ContentType?.MediaType != type)
            {
                return Results.NotFound();
            }

            ctx.Response.Headers.ContentDisposition = "attachment";
            ctx.Response.Headers.ContentSecurityPolicy = "default-src 'none'; sandbox";
            ctx.Response.Headers.XContentTypeOptions = "nosniff";
            ctx.Response.ContentType = type;
            ctx.Response.ContentLength = response.Content.Headers.ContentLength;
            await response.Content.CopyToAsync(ctx.Response.Body, ct);
            return Results.Empty;
        }).WithName("DownloadReaderCopy").RequireAuthorization();

        app.MapMethods("/engine-stream/{assetId:guid}", [HttpMethods.Get, HttpMethods.Head], ProxyEngineStreamAsync)
            .WithName("ProxyEngineMediaStream")
            .WithSummary("Proxies Engine media bytes through the Dashboard origin for browser media playback.")
            .RequireAuthorization();

        app.MapMethods("/engine-extra/{extraId:guid}/file", [HttpMethods.Get, HttpMethods.Head],
                (Guid extraId, HttpContext ctx, IHttpClientFactory httpFactory, CancellationToken ct) =>
                    ProxyEngineExtraAsync($"/api/v1/extras/{extraId:D}/file", ctx, httpFactory, ct))
            .WithName("ProxyEngineExtraFile")
            .WithSummary("Proxies one Extras file (guidebook, clip or picture) through the Dashboard origin so the browser can range-read it.")
            .RequireAuthorization();

        // Theme music (small extras D3): the theme tune next to a title, through the Dashboard origin. The Engine opens it only for a profile that
        // has theme music on and may open the title, and answers 404 otherwise.
        app.MapMethods("/engine-theme-music/{titleId:guid}", [HttpMethods.Get, HttpMethods.Head],
                (Guid titleId, HttpContext ctx, IHttpClientFactory httpFactory, CancellationToken ct) =>
                    ProxyEngineExtraAsync($"/api/v1/theme-music/{titleId:D}/file", ctx, httpFactory, ct))
            .WithName("ProxyEngineThemeMusic")
            .WithSummary("Proxies a title's theme tune through the Dashboard origin so the browser can read it.")
            .RequireAuthorization();

        app.MapGet("/engine-extra/{extraId:guid}/thumbnail",
                (Guid extraId, HttpContext ctx, IHttpClientFactory httpFactory, CancellationToken ct) =>
                    ProxyEngineExtraAsync($"/api/v1/extras/{extraId:D}/thumbnail", ctx, httpFactory, ct))
            .WithName("ProxyEngineExtraThumbnail")
            .WithSummary("Proxies an Extras card thumbnail through the Dashboard origin.")
            .RequireAuthorization();

        app.MapGet("/engine-subtitles/{assetId:guid}", async (Guid assetId, string? language, HttpContext ctx, IHttpClientFactory factory, CancellationToken ct) =>
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, $"/stream/{assetId:D}/subtitles?language={Uri.EscapeDataString(language ?? "en")}");
            using var response = await factory.CreateClient("EngineApi").SendAsync(request, HttpCompletionOption.ResponseHeadersRead, ct);
            ctx.Response.StatusCode = (int)response.StatusCode;
            CopyResponseHeaders(response, ctx.Response);
            await response.Content.CopyToAsync(ctx.Response.Body, ct);
        }).RequireAuthorization();

        // A subtitle stream inside the video file, as WebVTT (subtitle menu fix). The Engine extracts it once and keeps it.
        app.MapGet("/engine-embedded-subtitle/{assetId:guid}/{streamIndex:int}", async (Guid assetId, int streamIndex, HttpContext ctx, IHttpClientFactory factory, CancellationToken ct) =>
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, $"/stream/{assetId:D}/subtitles/embedded/{streamIndex}");
            using var response = await factory.CreateClient("EngineApi").SendAsync(request, HttpCompletionOption.ResponseHeadersRead, ct);
            ctx.Response.StatusCode = (int)response.StatusCode;
            CopyResponseHeaders(response, ctx.Response);
            await response.Content.CopyToAsync(ctx.Response.Body, ct);
        }).WithName("ProxyEngineEmbeddedSubtitle")
          .WithSummary("Proxies one embedded subtitle stream as WebVTT through the Dashboard origin.")
          .RequireAuthorization();

        // Scrub previews (Unified player v2 D9a): the index and sprite sheets of a video, through the Dashboard origin. The Engine applies the
        // same access checks as streaming the file and answers 404 when the profile may not play it.
        app.MapGet("/engine-scrub/{assetId:guid}/{file:regex(^(index\\.json|sheet-\\d{{3}}\\.jpg)$)}", async (Guid assetId, string file, HttpContext ctx, IHttpClientFactory factory, CancellationToken ct) =>
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, $"/stream/{assetId:D}/scrub/{Uri.EscapeDataString(file)}");
            using var response = await factory.CreateClient("EngineApi").SendAsync(request, HttpCompletionOption.ResponseHeadersRead, ct);
            ctx.Response.StatusCode = (int)response.StatusCode;
            CopyResponseHeaders(response, ctx.Response);
            await response.Content.CopyToAsync(ctx.Response.Body, ct);
        }).WithName("ProxyEngineScrubPreview")
          .WithSummary("Proxies one scrub-preview index or sprite sheet through the Dashboard origin.")
          .RequireAuthorization();

        // Video bookmark frames (Unified player v2 D21a): the still taken at a bookmark's time, through the Dashboard origin. The Engine shows it
        // only to a profile that may see the bookmark and answers 404 otherwise. The bookmark id is the only thing the route accepts.
        app.MapGet("/engine-bookmark-frame/{bookmarkId:guid}", async (Guid bookmarkId, HttpContext ctx, IHttpClientFactory factory, CancellationToken ct) =>
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, $"/api/v1/player/bookmarks/{bookmarkId:D}/frame");
            using var response = await factory.CreateClient("EngineApi").SendAsync(request, HttpCompletionOption.ResponseHeadersRead, ct);
            ctx.Response.StatusCode = (int)response.StatusCode;
            CopyResponseHeaders(response, ctx.Response);
            await response.Content.CopyToAsync(ctx.Response.Body, ct);
        }).WithName("ProxyEngineBookmarkFrame")
          .WithSummary("Proxies one video bookmark frame through the Dashboard origin.")
          .RequireAuthorization();

        app.MapGet("/engine-text-track/{assetId:guid}/{trackId:guid}", async (Guid assetId, Guid trackId, HttpContext ctx, IHttpClientFactory factory, CancellationToken ct) =>
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, $"/stream/{assetId:D}/text-tracks/{trackId:D}");
            using var response = await factory.CreateClient("EngineApi").SendAsync(request, HttpCompletionOption.ResponseHeadersRead, ct);
            ctx.Response.StatusCode = (int)response.StatusCode;
            CopyResponseHeaders(response, ctx.Response);
            await response.Content.CopyToAsync(ctx.Response.Body, ct);
        }).RequireAuthorization();

        // The log of every file an organising job moved, as a CSV download. The browser only ever talks to the Dashboard; the Engine
        // checks that the signed-in person is an administrator.
        app.MapGet("/engine-folder-log/{operationId:guid}", async (Guid operationId, HttpContext ctx, IHttpClientFactory factory, CancellationToken ct) =>
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, $"/settings/libraries/folders/jobs/{operationId:D}/log/export");
            using var response = await factory.CreateClient("EngineApi").SendAsync(request, HttpCompletionOption.ResponseHeadersRead, ct);
            ctx.Response.StatusCode = (int)response.StatusCode;
            CopyResponseHeaders(response, ctx.Response);
            await response.Content.CopyToAsync(ctx.Response.Body, ct);
        }).RequireAuthorization();

        // The small pictures kept with a person's activity are private to them, so the Engine is asked as the signed-in person.
        app.MapGet("/engine-activity-artwork/{key}", async (string key, string? scope, HttpContext ctx, IHttpClientFactory factory, CancellationToken ct) =>
        {
            if (!PersonalActivityArtworkPath.IsValidKey(key))
            {
                return Results.NotFound();
            }

            var path = PersonalActivityArtworkPath.EnginePath(key)
                + (string.IsNullOrWhiteSpace(scope) ? string.Empty : "?scope=" + Uri.EscapeDataString(scope));
            using var request = new HttpRequestMessage(HttpMethod.Get, path);
            using var response = await factory.CreateClient("EngineApi").SendAsync(request, HttpCompletionOption.ResponseHeadersRead, ct);
            ctx.Response.StatusCode = (int)response.StatusCode;
            CopyResponseHeaders(response, ctx.Response);
            await response.Content.CopyToAsync(ctx.Response.Body, ct);
            return Results.Empty;
        }).RequireAuthorization();

        // The CSV of exactly what the Activity filters show. Only the filters are passed on, never paging, and the Engine decides
        // whose activity the signed-in person may export.
        app.MapGet("/engine-activity-export", async (HttpContext ctx, IHttpClientFactory factory, CancellationToken ct) =>
        {
            var filters = ctx.Request.Query
                .Where(pair => PersonalActivityRequest.FilterKeys.Contains(pair.Key))
                .SelectMany(pair => pair.Value.Select(value => $"{Uri.EscapeDataString(pair.Key)}={Uri.EscapeDataString(value ?? string.Empty)}"))
                .ToArray();
            var path = "/api/v1/activity/export.csv" + (filters.Length == 0 ? string.Empty : "?" + string.Join('&', filters));
            using var request = new HttpRequestMessage(HttpMethod.Get, path);
            using var response = await factory.CreateClient("EngineApi").SendAsync(request, HttpCompletionOption.ResponseHeadersRead, ct);
            ctx.Response.StatusCode = (int)response.StatusCode;
            CopyResponseHeaders(response, ctx.Response);
            await response.Content.CopyToAsync(ctx.Response.Body, ct);
        }).RequireAuthorization();

        app.MapMethods(
                "/engine-hls/{grant}/{packageId:guid}/{**resourcePath}",
                [HttpMethods.Get, HttpMethods.Head],
                ProxyEngineHlsAsync)
            .WithName("ProxyEngineAdaptiveHls")
            .WithSummary("Proxies one signed adaptive HLS package through the Dashboard origin.")
            .RequireAuthorization();

        app.MapMethods("/engine-image/{**enginePath}", [HttpMethods.Get, HttpMethods.Head], ProxyEngineImageAsync)
            .WithName("ProxyEngineImage")
            .WithSummary("Proxies authenticated Engine artwork through the Dashboard origin.")
            .RequireAuthorization();

        return app;
    }

    private static async Task ProxyEngineStreamAsync(
        Guid assetId,
        HttpContext ctx,
        IHttpClientFactory httpFactory,
        CancellationToken ct)
    {
        var client = httpFactory.CreateClient("EngineApi");
        using var request = new HttpRequestMessage(HttpMethod.Get, $"/stream/{assetId:D}");
        CopyRequestHeader(ctx, request, "Range");
        CopyRequestHeader(ctx, request, "If-Range");

        using var response = await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, ct);
        ctx.Response.StatusCode = (int)response.StatusCode;
        CopyResponseHeaders(response, ctx.Response);

        if (HttpMethods.IsHead(ctx.Request.Method))
        {
            return;
        }

        await response.Content.CopyToAsync(ctx.Response.Body, ct);
    }

    private static async Task ProxyEngineExtraAsync(
        string enginePath,
        HttpContext ctx,
        IHttpClientFactory httpFactory,
        CancellationToken ct)
    {
        var client = httpFactory.CreateClient("EngineApi");
        using var request = new HttpRequestMessage(
            HttpMethods.IsHead(ctx.Request.Method) ? HttpMethod.Head : HttpMethod.Get,
            enginePath);
        CopyRequestHeader(ctx, request, "Range");
        CopyRequestHeader(ctx, request, "If-Range");

        using var response = await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, ct);
        ctx.Response.StatusCode = (int)response.StatusCode;
        CopyResponseHeaders(response, ctx.Response);
        if (!HttpMethods.IsHead(ctx.Request.Method))
        {
            await response.Content.CopyToAsync(ctx.Response.Body, ct);
        }
    }

    private static async Task ProxyEngineHlsAsync(
        string grant,
        Guid packageId,
        string? resourcePath,
        HttpContext ctx,
        IHttpClientFactory httpFactory,
        CancellationToken ct)
    {
        var normalizedPath = (resourcePath ?? string.Empty).Replace('\\', '/').TrimStart('/');
        if (string.IsNullOrWhiteSpace(normalizedPath)
            || normalizedPath.Split('/').Any(segment => segment is ".." or "." || string.IsNullOrWhiteSpace(segment)))
        {
            ctx.Response.StatusCode = StatusCodes.Status404NotFound;
            return;
        }

        var client = httpFactory.CreateClient("EngineApi");
        using var request = new HttpRequestMessage(
            HttpMethods.IsHead(ctx.Request.Method) ? HttpMethod.Head : HttpMethod.Get,
            $"/stream/hls/{Uri.EscapeDataString(grant)}/{packageId:D}/{normalizedPath}");
        using var response = await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, ct);
        ctx.Response.StatusCode = (int)response.StatusCode;
        CopyResponseHeaders(response, ctx.Response);
        if (!HttpMethods.IsHead(ctx.Request.Method))
        {
            await response.Content.CopyToAsync(ctx.Response.Body, ct);
        }
    }

    private static Task ProxyEngineImageAsync(
        string enginePath,
        HttpContext ctx,
        IHttpClientFactory httpFactory,
        CancellationToken ct) =>
        EngineImageProxyEndpoint.HandleAsync(enginePath, ctx, httpFactory.CreateClient("EngineArtwork"), ct);

    private static void CopyRequestHeader(HttpContext ctx, HttpRequestMessage request, string headerName)
    {
        if (ctx.Request.Headers.TryGetValue(headerName, out var values))
        {
            request.Headers.TryAddWithoutValidation(headerName, values.ToArray());
        }
    }

    private static void CopyResponseHeaders(HttpResponseMessage source, HttpResponse target)
    {
        foreach (var header in source.Headers)
        {
            target.Headers[header.Key] = header.Value.ToArray();
        }

        foreach (var header in source.Content.Headers)
        {
            target.Headers[header.Key] = header.Value.ToArray();
        }

        target.Headers.Remove("transfer-encoding");
    }
}

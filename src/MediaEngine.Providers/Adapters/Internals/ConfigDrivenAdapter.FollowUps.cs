using System.Globalization;
using System.Net;
using System.Net.Http.Headers;
using System.Text.Json.Nodes;
using MediaEngine.Domain.Configuration;
using MediaEngine.Domain.Jobs;
using MediaEngine.Providers.Models;
using MediaEngine.Providers.Services;
using Microsoft.Extensions.Logging;

namespace MediaEngine.Providers.Adapters;

public sealed partial class ConfigDrivenAdapter
{
    /// <summary>
    /// Runs the provider's declared <c>follow_ups</c> that apply to this request, in order, each
    /// adding claims from one more lookup. A follow-up that cannot run (missing input, no key)
    /// is skipped; one that fails keeps the claims gathered before it, as its <c>on_error</c> says.
    /// </summary>
    private async Task<IReadOnlyList<ProviderClaim>> RunFollowUpsAsync(
        IReadOnlyList<ProviderClaim> claims,
        JsonNode resultNode,
        ProviderLookupRequest request,
        CancellationToken ct)
    {
        var current = claims;
        foreach (var followUp in _config.FollowUps ?? [])
        {
            if (!followUp.AppliesTo(request.MediaType))
            {
                continue;
            }

            var working = current.ToList();
            try
            {
                await RunLookupAsync(followUp, working, resultNode, resultNode, request, ct).ConfigureAwait(false);
                current = working;
            }
            catch (Exception ex) when (ex is not OperationCanceledException
                && followUp.OnError == FollowUpErrorPolicies.LogAndContinue)
            {
                _logger.LogDebug(ex, "{Provider}: follow-up '{FollowUp}' failed for {MediaType}",
                    Name, followUp.Name, request.MediaType);
            }
        }

        return current;
    }

    private async Task RunLookupAsync(
        LookupFollowUpConfiguration lookup,
        List<ProviderClaim> claims,
        JsonNode parent,
        JsonNode resultNode,
        ProviderLookupRequest request,
        CancellationToken ct)
    {
        if (lookup.Rules.Any(r => r.Kind == ClaimRuleKinds.MatchedIssueCredits)
            && !ComicAppearances.NeedsCredits(resultNode))
        {
            return;
        }

        var variables = ResolveLookupInputs(lookup, claims, parent, resultNode, request);
        if (variables is null)
        {
            return;
        }

        var url = BuildLookupUrl(lookup, variables, request);
        if (url is null)
        {
            return;
        }

        var response = await FetchLookupAsync(lookup, url, variables, ct).ConfigureAwait(false);
        if (response is null)
        {
            return;
        }

        if (lookup.RequiredPaths.Any(path => JsonPathEvaluator.Evaluate(response, path) is null))
        {
            return;
        }

        var context = new ClaimRuleContext(Name, request.MediaType, variables);
        foreach (var rule in lookup.Rules)
        {
            if (rule.Kind == ClaimRuleKinds.MatchedIssueCredits)
            {
                if (response["results"] is JsonObject detail && ComicAppearances.SameIssue(resultNode, detail))
                {
                    // Use only the declared credit rules, never replace the selected identity or cover.
                    foreach (var extra in ApplyResultRules([], detail, request))
                    {
                        if (!claims.Any(c => c.Key == extra.Key && c.Value == extra.Value))
                        {
                            claims.Add(extra);
                        }
                    }
                }
                continue;
            }
            if (rule.Kind == ClaimRuleKinds.PagedSequence)
            {
                await ApplyPagedSequenceAsync(claims, response, rule, lookup.Add, context, request, ct).ConfigureAwait(false);
                continue;
            }

            if (rule.Kind != ClaimRuleKinds.Lookup)
            {
                ClaimRuleEngine.Apply(claims, response, rule, lookup.Add, context);
                continue;
            }

            try
            {
                await RunLookupAsync(rule.Lookup!, claims, response, resultNode, request, ct).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is not OperationCanceledException
                && rule.Lookup!.OnError == FollowUpErrorPolicies.LogAndContinue)
            {
                _logger.LogDebug(ex, "{Provider}: follow-up '{FollowUp}' failed", Name, rule.Lookup.Name);
            }
        }
    }

    /// <summary>Returns the input variables, or <c>null</c> when a required one is blank.</summary>
    private Dictionary<string, string>? ResolveLookupInputs(
        LookupFollowUpConfiguration lookup,
        List<ProviderClaim> claims,
        JsonNode parent,
        JsonNode resultNode,
        ProviderLookupRequest request)
    {
        var variables = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var (declared, sources) in lookup.Inputs)
        {
            var optional = declared.EndsWith('?');
            var name = optional ? declared[..^1] : declared;
            var value = sources
                .Select(source => ResolveLookupSource(source, claims, parent, resultNode, request))
                .FirstOrDefault(candidate => !string.IsNullOrWhiteSpace(candidate));
            if (string.IsNullOrWhiteSpace(value))
            {
                if (optional)
                {
                    continue;
                }

                return null;
            }

            variables[name] = value;
        }

        return variables;
    }

    private static string? ResolveLookupSource(
        string source,
        List<ProviderClaim> claims,
        JsonNode parent,
        JsonNode resultNode,
        ProviderLookupRequest request)
    {
        var separator = source.IndexOf(':', StringComparison.Ordinal);
        var kind = separator < 0 ? source : source[..separator];
        var path = separator < 0 ? string.Empty : source[(separator + 1)..];
        return kind switch
        {
            LookupSourceKinds.Claim => claims
                .FirstOrDefault(claim => string.Equals(claim.Key, path, StringComparison.OrdinalIgnoreCase))?.Value,
            LookupSourceKinds.Result => JsonPathEvaluator.GetStringValue(JsonPathEvaluator.Evaluate(resultNode, path)),
            LookupSourceKinds.Parent => JsonPathEvaluator.GetStringValue(JsonPathEvaluator.Evaluate(parent, path)),
            LookupSourceKinds.Request => ResolveRequestField(request, path),
            LookupSourceKinds.Hint => request.Hints?.GetValueOrDefault(path),
            _ => null,
        };
    }

    private string? BuildLookupUrl(
        LookupFollowUpConfiguration lookup,
        Dictionary<string, string> variables,
        ProviderLookupRequest request)
    {
        // The provider's own API address wins over the one the caller passed in.
        var baseUrl = _config.Endpoints.GetValueOrDefault("api") ?? ResolveBaseUrl(request);
        if (string.IsNullOrWhiteSpace(baseUrl)
            || (lookup.Url.Contains("{api_key}", StringComparison.Ordinal) && string.IsNullOrWhiteSpace(EffectiveApiKey)))
        {
            return null;
        }

        return ExpandUrlTemplate(lookup.Url, baseUrl, variables)
            .Replace("{locale}", Uri.EscapeDataString(
                $"{request.Language.ToLowerInvariant()}-{request.Country.ToUpperInvariant()}"), StringComparison.Ordinal);
    }

    /// <summary>Fills <c>{base_url}</c>, <c>{api_key}</c> and the named values (URI-escaped) into a URL template.</summary>
    private string ExpandUrlTemplate(string template, string baseUrl, IReadOnlyDictionary<string, string> values)
    {
        var url = template
            .Replace("{base_url}", baseUrl.TrimEnd('/'), StringComparison.Ordinal)
            .Replace("{api_key}", Uri.EscapeDataString(EffectiveApiKey ?? string.Empty), StringComparison.Ordinal);
        foreach (var (name, value) in values)
        {
            url = url.Replace("{" + name + "}", Uri.EscapeDataString(value), StringComparison.Ordinal);
        }

        return url;
    }

    private Task<JsonNode?> FetchLookupAsync(
        LookupFollowUpConfiguration lookup,
        string url,
        Dictionary<string, string> variables,
        CancellationToken ct)
    {
        if (lookup.Cache?.Store != FollowUpCacheStores.Memory)
        {
            return FetchJsonAsync(url, useResponseCache: lookup.Cache is not null, notFoundIsError: false, ct);
        }

        var key = lookup.Cache.Key is null
            ? url
            : ClaimRuleEngine.ExpandVariables(lookup.Cache.Key, variables);
        return FetchRememberedJsonAsync(key, url, ct);
    }

    /// <summary>A remembered JSON answer; every caller gets its own copy, so one cannot change what another reads.</summary>
    private async Task<JsonNode?> FetchRememberedJsonAsync(string key, string url, CancellationToken ct) =>
        (await _jsonLookups.GetAsync(LookupMemo<int>.Key(BuildCacheKey(url), ComputeSha256(key)),
            token => FetchJsonAsync(url, useResponseCache: false, notFoundIsError: true, token),
            static value => value is not null && !EmptyProviderAnswer.IsEmpty(value.ToJsonString()), ct)
            .ConfigureAwait(false))?.DeepClone();

    // Coalesce only transport. Each caller navigates its own JSON and independently
    // validates the edition, episode, issue or release against the local evidence.
    private readonly SharedWalkMemo<JsonNode?> _pendingReads = new(TimeSpan.Zero);

    private async Task<JsonNode?> FetchJsonAsync(
        string url, bool useResponseCache, bool notFoundIsError, CancellationToken ct)
    {
        var cacheKey = BuildCacheKey(url);
        var readKey = $"{cacheKey}:{useResponseCache}:{notFoundIsError}";
        var answer = await _pendingReads.GetAsync(readKey,
            token => ReadJsonAsync(url, cacheKey, useResponseCache, notFoundIsError, token),
            static _ => false, ct).ConfigureAwait(false);
        return answer?.DeepClone();
    }

    private async Task<JsonNode?> ReadJsonAsync(
        string url, string cacheKey, bool useResponseCache, bool notFoundIsError, CancellationToken ct)
    {
        var ttl = _config.CacheTtlHours ?? 168;
        var cache = useResponseCache && ttl > 0 ? _responseCache : null;
        string? etag = null;
        if (cache is not null)
        {
            var cached = await cache.FindAsync(cacheKey, ct).ConfigureAwait(false);
            if (cached is not null)
            {
                try { return ParseResponse(cached.ResponseJson); }
                catch (ProviderUnavailableException)
                {
                    _logger.LogDebug("{Provider} cached an invalid document, fetching it again", Name);
                }
            }
            else
            {
                etag = await cache.FindExpiredEtagAsync(cacheKey, ct).ConfigureAwait(false);
            }
        }

        _retryWindow.Check();
        using var client = _httpFactory.CreateClient(_config.Name);
        using var request = new HttpRequestMessage(HttpMethod.Get, url);
        ApplyConfiguredAuthorization(request);
        if (!string.IsNullOrEmpty(etag))
        {
            request.Headers.IfNoneMatch.Add(new EntityTagHeaderValue($"\"{etag}\""));
        }

        using var response = await _rateLimiter.ExecuteAsync(
            Name, _config.RateLimit, token => SendLookupAsync(client, request, token), ct).ConfigureAwait(false);

        if (response.StatusCode == HttpStatusCode.NotModified && cache is not null)
        {
            await cache.RefreshExpiryAsync(cacheKey, ttl, ct).ConfigureAwait(false);
            var refreshed = await cache.FindAsync(cacheKey, ct).ConfigureAwait(false);
            return refreshed is null
                ? throw new ProviderUnavailableException("The revalidated response is missing.")
                : ParseResponse(refreshed.ResponseJson);
        }
        if (response.StatusCode == HttpStatusCode.NotFound && !notFoundIsError)
        {
            return null;
        }

        response.EnsureSuccessStatusCode();
        if (response.StatusCode == HttpStatusCode.NoContent)
        {
            return null;
        }

        var body = await response.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
        var json = ParseResponse(body);
        if (cache is not null && json is not null && !EmptyProviderAnswer.IsEmpty(body))
        {
            await cache.UpsertAsync(cacheKey, _providerId.ToString(), ComputeSha256(url),
                body, response.Headers.ETag?.Tag?.Trim('"'), ttl, ct).ConfigureAwait(false);
        }

        return json;
    }

    private static JsonNode? ParseResponse(string body)
    {
        try { return JsonNode.Parse(body); }
        catch (System.Text.Json.JsonException ex)
        {
            throw new ProviderUnavailableException("The provider returned an unreadable document.", ex);
        }
    }

    /// <summary>Adds the bearer or basic header the provider's <c>http_client</c> asks for.</summary>
    private void ApplyConfiguredAuthorization(HttpRequestMessage request)
    {
        if (_config.HttpClient is { ApiKeyDelivery: "bearer" } && !string.IsNullOrWhiteSpace(EffectiveApiKey))
        {
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", EffectiveApiKey);
        }
        else if (_config.HttpClient is { ApiKeyDelivery: "basic" }
            && !string.IsNullOrWhiteSpace(_config.HttpClient.Username)
            && !string.IsNullOrWhiteSpace(_config.HttpClient.Password))
        {
            var credentials = Convert.ToBase64String(System.Text.Encoding.UTF8.GetBytes(
                $"{_config.HttpClient.Username}:{_config.HttpClient.Password}"));
            request.Headers.Authorization = new AuthenticationHeaderValue("Basic", credentials);
        }
    }
}

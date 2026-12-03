using System.Buffers.Text;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace MediaEngine.TestSupport;

/// <summary>One call the fake received: what was asked, with the form fields and bearer token present, never a secret value.</summary>
public sealed record FakeTuvimaIdRequest(string Method, string Path, string Query, bool HadBearer, IReadOnlyDictionary<string, string> Form, string? Body);

/// <summary>
/// An in-process stand-in for Tuvima ID that follows the self-hosted apps contract (engineering/contracts/self-hosted-apps-contract.md):
/// discovery, the device flow for linking, <c>POST api/servers</c>, the server token endpoint with strict <c>private_key_jwt</c> checks
/// (typ, aud with its trailing slash, iss = sub = client id, a short life, a jti that works once, the signature), <c>api/servers/me</c>
/// (GET, PATCH, DELETE, keys, people), plan proof, the changes feed and the pushed authorization request endpoint. It is a message handler,
/// so no socket is opened. Later packets extend it (invitations, address, doorbell). Every request is recorded in <see cref="Requests"/>.
/// </summary>
public sealed class FakeTuvimaId : HttpMessageHandler
{
    public static readonly Uri Issuer = new("https://id.test/");

    public const string AppClientId = "tuvima-library";
    public const string DeviceCodeValue = "device-code-1";
    public const string UserCodeValue = "KQ7M-4TXD";
    public const string SubscribeUrl = "https://id.test/subscribe";

    private readonly object _gate = new();
    private readonly TimeProvider _clock;
    private readonly HashSet<string> _usedJti = [];
    private readonly Dictionary<string, FakeServer> _servers = [];
    private readonly Dictionary<string, (string ClientId, DateTimeOffset Expires)> _serverTokens = [];
    private readonly Dictionary<string, DateTimeOffset> _linkTokens = [];
    private readonly List<(long Seq, JsonObject Change)> _feed = [];
    private long _feedSequence;
    private int _cursorEpoch = 1;
    private readonly Dictionary<string, (ECDsa Key, bool Published)> _planKeys = [];
    private string _planKeyId = "pp-1";
    private bool _deviceApproved;

    public FakeTuvimaId(TimeProvider? clock = null)
    {
        _clock = clock ?? TimeProvider.System;
        _planKeys["pp-1"] = (ECDsa.Create(ECCurve.NamedCurves.nistP256), true);
    }

    private sealed class FakeServer
    {
        public required string ServerId { get; init; }
        public required string ClientId { get; init; }
        public required string Hostname { get; init; }
        public required string Name { get; set; }
        public required ECDsa PublicKey { get; set; }
        public bool ShowOwnerName { get; set; }
        public List<string> RedirectUris { get; set; } = [];
        public string? SuspendedReason { get; set; }
    }

    // ---- what tests record and control -----------------------------------------------------------------------------------------------

    public List<FakeTuvimaIdRequest> Requests { get; } = [];

    /// <summary>Why each refused assertion was refused (a short code such as <c>jti_reused</c>, <c>wrong_aud</c>, <c>exp_too_long</c>).</summary>
    public List<string> AssertionRejections { get; } = [];

    public int TokenRequestCount { get; private set; }

    public int DeviceCodePollCount { get; private set; }

    public int ServerCount { get { lock (_gate) { return _servers.Count; } } }

    public bool HasServers => ServerCount > 0;

    public string? LastRegisteredClientId { get; private set; }

    public string? LastRegisteredHostname { get; private set; }

    /// <summary>The device flow answers, set by tests. Approval makes the next token poll succeed once.</summary>
    public void ApproveDevice() => _deviceApproved = true;

    public bool DenyDevice { get; set; }

    public bool ExpireDevice { get; set; }

    public bool SlowDownNext { get; set; }

    public bool PlanRequired { get; set; }

    public bool AppUnavailable { get; set; }

    public int ServerLimit { get; set; } = 3;

    /// <summary>When set, the next registration is refused with this 400 code (for example <c>bad_name</c>) before the linking token is used.</summary>
    public string? RefuseNextRegistrationWith { get; set; }

    public bool RefuseNextKeyRotation { get; set; }

    /// <summary>Answers every device authorization request with 503 while true.</summary>
    public bool DeviceEndpointDown { get; set; }

    public bool TokenEndpointDown { get; set; }

    /// <summary>How far the <c>Date</c> header of every answer is from the fake's clock: Tuvima ID's clock being off, as seen by the server.</summary>
    public TimeSpan DateHeaderOffset { get; set; }

    /// <summary>Counts down each token poll: while above zero the answer is a 503.</summary>
    public int RegistrationFailuresBeforeSuccess { get; set; }

    public string PlanProof { get; set; } = "plan-proof-1";

    /// <summary>Tuvima's side of "the owner removed this server on Your servers": the client is deleted at once.</summary>
    public void UnlinkOnTuvimaSide(string clientId)
    {
        lock (_gate)
        {
            _servers.Remove(clientId);
        }
    }

    /// <summary>Makes every linking token already handed out run out (so registering with one answers 401 unauthorized).</summary>
    public void ExpireLinkTokens()
    {
        lock (_gate)
        {
            foreach (var token in _linkTokens.Keys.ToArray())
            {
                _linkTokens[token] = DateTimeOffset.MinValue;
            }
        }
    }

    public void SuspendServer(string clientId, string reason)
    {
        lock (_gate)
        {
            _servers[clientId].SuspendedReason = reason;
        }
    }

    /// <summary>Adds a change to the feed. A call with the cursor of an earlier call returns it; a call without a cursor returns only removals (a snapshot, contract 5).</summary>
    public void RestoreServer(string clientId)
    {
        lock (_gate)
        {
            _servers[clientId].SuspendedReason = null;
        }
    }

    public void QueueChange(JsonObject change)
    {
        lock (_gate)
        {
            _feed.Add((++_feedSequence, change));
        }
    }

    public void QueueChange(string type, string? sub = null, string? name = null, string? reason = null)
    {
        var change = new JsonObject { ["type"] = type };
        if (sub is not null)
        {
            change["sub"] = sub;
        }

        if (name is not null)
        {
            change["name"] = name;
        }

        if (reason is not null)
        {
            change["reason"] = reason;
        }

        QueueChange(change);
    }

    /// <summary>How many changes one call returns (the contract says up to 100); more than that sets <c>more</c>.</summary>
    public int ChangesPageSize { get; set; } = 100;

    /// <summary>Makes every cursor handed out so far run out (the next call with one answers 410 cursor_expired).</summary>
    public void ExpireChangesCursors()
    {
        lock (_gate)
        {
            _cursorEpoch++;
        }
    }

    // ---- plan proof (contract 6) ----------------------------------------------------------------------------------------------------

    /// <summary>When true, registration and <c>plan-proof</c> answer with a real signed proof built from the settings below; when false they answer the plain text in <see cref="PlanProof"/>.</summary>
    public bool SignedPlanProofs { get; set; }

    /// <summary><c>active</c>, <c>grace</c> or <c>paused</c>.</summary>
    public string PlanStatus { get; set; } = "active";

    public IReadOnlyList<string> PlanFeatures { get; set; } = ["sign_in", "connect", "watch_chat", "watch_plus"];

    public DateTimeOffset? PlanPaidThrough { get; set; }

    public DateTimeOffset? PlanGraceUntil { get; set; }

    /// <summary>Moves <c>iat</c> (and so <c>exp</c>) away from the fake's clock, to make a proof issued in the future.</summary>
    public TimeSpan PlanProofIssuedAtOffset { get; set; }

    /// <summary>Overrides <c>exp</c>; null gives 8 days after <c>iat</c>, or <c>graceUntil</c> when that comes sooner.</summary>
    public DateTimeOffset? PlanProofExpiresAt { get; set; }

    public string? PlanProofAudienceOverride { get; set; }

    public string? PlanProofSubjectOverride { get; set; }

    public string? PlanProofIssuerOverride { get; set; }

    public string PlanProofHeaderType { get; set; } = "tuvima-plan+jwt";

    /// <summary>Signs the next proofs with this key (not a published one) to make a bad signature.</summary>
    public ECDsa? PlanProofSignerOverride { get; set; }

    public int PlanProofVersion { get; set; } = 1;

    /// <summary>The next proofs are signed by this key (by id) instead of the current one; it need not be published.</summary>
    public void UsePlanProofKey(string keyId) => _planKeyId = keyId;

    /// <summary>Makes a new signing key. Published keys appear in the key list; an unpublished one lets a test sign with a key id the server does not know yet.</summary>
    public void AddPlanProofKey(string keyId, bool published)
    {
        lock (_gate)
        {
            _planKeys[keyId] = (ECDsa.Create(ECCurve.NamedCurves.nistP256), published);
        }
    }

    public void PublishPlanProofKey(string keyId)
    {
        lock (_gate)
        {
            _planKeys[keyId] = (_planKeys[keyId].Key, true);
        }
    }

    public string ServerIdOf(string clientId)
    {
        lock (_gate)
        {
            return _servers[clientId].ServerId;
        }
    }

    /// <summary>Signs a proof for the given server with the current settings. <paramref name="signWith"/> signs it with another key (to make a bad signature).</summary>
    public string MintPlanProof(string clientId, string serverId, ECDsa? signWith = null)
    {
        var now = _clock.GetUtcNow() + PlanProofIssuedAtOffset;
        var expires = PlanProofExpiresAt
            ?? (PlanGraceUntil is { } grace && grace < now.AddDays(8) ? (grace > now ? grace : now.AddHours(1)) : now.AddDays(8));
        var payload = new JsonObject
        {
            ["iss"] = PlanProofIssuerOverride ?? Issuer.AbsoluteUri,
            ["aud"] = PlanProofAudienceOverride ?? clientId,
            ["sub"] = PlanProofSubjectOverride ?? serverId,
            ["v"] = PlanProofVersion,
            ["iat"] = now.ToUnixTimeSeconds(),
            ["exp"] = expires.ToUnixTimeSeconds(),
            ["jti"] = Base64Url.EncodeToString(RandomNumberGenerator.GetBytes(12)),
            ["status"] = PlanStatus,
            ["features"] = new JsonArray(PlanStatus == "paused" ? [] : PlanFeatures.Select(feature => (JsonNode?)JsonValue.Create(feature)).ToArray()),
            ["limits"] = new JsonObject { ["servers"] = 3 },
        };
        if (PlanPaidThrough is { } paid)
        {
            payload["paidThrough"] = paid.UtcDateTime.ToString("yyyy-MM-dd'T'HH:mm:ss'Z'", System.Globalization.CultureInfo.InvariantCulture);
        }

        if (PlanGraceUntil is { } until)
        {
            payload["graceUntil"] = until.UtcDateTime.ToString("yyyy-MM-dd'T'HH:mm:ss'Z'", System.Globalization.CultureInfo.InvariantCulture);
        }

        var header = new JsonObject { ["alg"] = "ES256", ["typ"] = PlanProofHeaderType, ["kid"] = _planKeyId };
        var input = $"{Base64Url.EncodeToString(Encoding.UTF8.GetBytes(header.ToJsonString()))}.{Base64Url.EncodeToString(Encoding.UTF8.GetBytes(payload.ToJsonString()))}";
        var key = signWith ?? PlanProofSignerOverride ?? _planKeys[_planKeyId].Key;
        return $"{input}.{Base64Url.EncodeToString(key.SignData(Encoding.ASCII.GetBytes(input), HashAlgorithmName.SHA256))}";
    }

    private string ProofFor(FakeServer server) => SignedPlanProofs ? MintPlanProof(server.ClientId, server.ServerId) : PlanProof;

    private object PlanProofKeyList() => new
    {
        keys = _planKeys.Where(pair => pair.Value.Published).Select(pair =>
        {
            var point = pair.Value.Key.ExportParameters(false).Q;
            return new { kty = "EC", crv = "P-256", use = "sig", alg = "ES256", kid = pair.Key, x = Base64Url.EncodeToString(point.X!), y = Base64Url.EncodeToString(point.Y!) };
        }).ToArray(),
    };

    private HttpResponseMessage Changes(Uri uri)
    {
        var after = uri.Query.TrimStart('?').Split('&', StringSplitOptions.RemoveEmptyEntries)
            .Select(pair => pair.Split('=', 2))
            .Where(parts => parts[0] == "after")
            .Select(parts => parts.Length > 1 ? Uri.UnescapeDataString(parts[1]) : string.Empty)
            .FirstOrDefault();
        if (after is null)
        {
            // No cursor: a snapshot of removed people and a fresh cursor.
            var removed = _feed
                .Where(entry => (string?)entry.Change["type"] is "person_removed" or "account_closed")
                .Select(entry => new JsonObject { ["type"] = "person_removed", ["sub"] = (string?)entry.Change["sub"] })
                .ToArray();
            return Json(HttpStatusCode.OK, new { cursor = $"cur-{_cursorEpoch}-{_feedSequence}", changes = removed, more = false });
        }

        var parts = after.Split('-');
        if (parts.Length != 3 || parts[0] != "cur" || parts[1] != _cursorEpoch.ToString(System.Globalization.CultureInfo.InvariantCulture) || !long.TryParse(parts[2], out var seen))
        {
            return Json(HttpStatusCode.Gone, new { error = "cursor_expired" });
        }

        var later = _feed.Where(entry => entry.Seq > seen).ToArray();
        var page = later.Take(ChangesPageSize).ToArray();
        var last = page.Length == 0 ? seen : page[^1].Seq;
        return Json(HttpStatusCode.OK, new
        {
            cursor = $"cur-{_cursorEpoch}-{last}",
            changes = page.Select(entry => entry.Change.DeepClone()).ToArray(),
            more = later.Length > page.Length,
        });
    }

    public string? ServerName(string clientId)
    {
        lock (_gate)
        {
            return _servers.TryGetValue(clientId, out var server) ? server.Name : null;
        }
    }

    public IReadOnlyList<string> RedirectUrisOf(string clientId)
    {
        lock (_gate)
        {
            return _servers[clientId].RedirectUris.ToArray();
        }
    }

    /// <summary>The thumbprint (RFC 7638) of the public key Tuvima ID currently holds for the server.</summary>
    public string? PublicKeyThumbprintOf(string clientId)
    {
        lock (_gate)
        {
            return _servers.TryGetValue(clientId, out var server) ? Thumbprint(server.PublicKey) : null;
        }
    }

    public static string Thumbprint(ECDsa key)
    {
        var parameters = key.ExportParameters(false);
        var canonical = $"{{\"crv\":\"P-256\",\"kty\":\"EC\",\"x\":\"{Base64Url.EncodeToString(parameters.Q.X!)}\",\"y\":\"{Base64Url.EncodeToString(parameters.Q.Y!)}\"}}";
        return Base64Url.EncodeToString(SHA256.HashData(Encoding.UTF8.GetBytes(canonical)));
    }

    /// <summary>Signs an assertion with any settings, so tests can break one rule at a time.</summary>
    public static string SignAssertion(
        ECDsa key, string clientId, string audience, DateTimeOffset issuedAt, TimeSpan life, string? jti = null, string type = "client-authentication+jwt")
    {
        var header = new JsonObject { ["alg"] = "ES256", ["typ"] = type };
        var payload = new JsonObject
        {
            ["iss"] = clientId,
            ["sub"] = clientId,
            ["aud"] = audience,
            ["iat"] = issuedAt.ToUnixTimeSeconds(),
            ["exp"] = (issuedAt + life).ToUnixTimeSeconds(),
            ["jti"] = jti ?? Base64Url.EncodeToString(RandomNumberGenerator.GetBytes(12)),
        };
        var input = $"{Base64Url.EncodeToString(Encoding.UTF8.GetBytes(header.ToJsonString()))}.{Base64Url.EncodeToString(Encoding.UTF8.GetBytes(payload.ToJsonString()))}";
        return $"{input}.{Base64Url.EncodeToString(key.SignData(Encoding.ASCII.GetBytes(input), HashAlgorithmName.SHA256))}";
    }

    // ---- the contract ---------------------------------------------------------------------------------------------------------------

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        var form = new Dictionary<string, string>(StringComparer.Ordinal);
        string? body = null;
        if (request.Content is not null)
        {
            body = await request.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
            if (request.Content.Headers.ContentType?.MediaType == "application/x-www-form-urlencoded")
            {
                foreach (var pair in body.Split('&', StringSplitOptions.RemoveEmptyEntries))
                {
                    var parts = pair.Split('=', 2);
                    form[Uri.UnescapeDataString(parts[0].Replace('+', ' '))] = parts.Length > 1 ? Uri.UnescapeDataString(parts[1].Replace('+', ' ')) : string.Empty;
                }
            }
        }

        var uri = request.RequestUri!;
        var recorded = new FakeTuvimaIdRequest(
            request.Method.Method, uri.AbsolutePath, uri.Query, request.Headers.Authorization is not null, form, form.Count == 0 ? body : null);
        lock (_gate)
        {
            Requests.Add(recorded);
            var response = Route(request, uri, form, body);
            response.Headers.Date = _clock.GetUtcNow() + DateHeaderOffset;
            return response;
        }
    }

    private HttpResponseMessage Route(HttpRequestMessage request, Uri uri, Dictionary<string, string> form, string? body)
    {
        var path = uri.AbsolutePath;
        if (uri.Host != Issuer.Host)
        {
            return Json(HttpStatusCode.NotFound, new { error = "not_found" });
        }

        return (request.Method.Method, path) switch
        {
            ("GET", "/.well-known/openid-configuration") => Json(HttpStatusCode.OK, Discovery()),
            ("POST", "/connect/device") => DeviceAuthorization(form),
            ("POST", "/connect/token") => Token(form),
            ("POST", "/connect/par") => PushedRequest(form),
            ("GET", "/.well-known/plan-proof-keys") => Json(HttpStatusCode.OK, PlanProofKeyList()),
            ("POST", "/api/servers") => Register(request, body),
            _ when path.StartsWith("/api/servers/me", StringComparison.Ordinal) => Me(request, uri, body),
            _ => Json(HttpStatusCode.NotFound, new { error = "not_found" }),
        };
    }

    private static object Discovery() => new Dictionary<string, object>
    {
        ["issuer"] = Issuer.AbsoluteUri,
        ["authorization_endpoint"] = "https://id.test/connect/authorize",
        ["pushed_authorization_request_endpoint"] = "https://id.test/connect/par",
        ["token_endpoint"] = "https://id.test/connect/token",
        ["device_authorization_endpoint"] = "https://id.test/connect/device",
        ["end_session_endpoint"] = "https://id.test/connect/logout",
        ["jwks_uri"] = "https://id.test/.well-known/jwks",
        ["tuvima_plan_proof_keys_uri"] = "https://id.test/.well-known/plan-proof-keys",
        ["tuvima_servers_api"] = "https://id.test/api/servers/",
        ["code_challenge_methods_supported"] = new[] { "S256" },
    };

    private HttpResponseMessage DeviceAuthorization(Dictionary<string, string> form)
    {
        if (DeviceEndpointDown)
        {
            return Json(HttpStatusCode.ServiceUnavailable, new { error = "temporarily_unavailable" });
        }

        if (form.GetValueOrDefault("client_id") != AppClientId || form.GetValueOrDefault("scope") != "servers:link")
        {
            return Json(HttpStatusCode.BadRequest, new { error = "invalid_request" });
        }

        _deviceApproved = false;
        return Json(HttpStatusCode.OK, new
        {
            device_code = DeviceCodeValue,
            user_code = UserCodeValue,
            verification_uri = "https://id.test/link",
            verification_uri_complete = "https://id.test/link?user_code=" + UserCodeValue,
            expires_in = 600,
            interval = 5,
        });
    }

    private HttpResponseMessage Token(Dictionary<string, string> form)
    {
        TokenRequestCount++;
        if (TokenEndpointDown)
        {
            return Json(HttpStatusCode.ServiceUnavailable, new { error = "temporarily_unavailable" });
        }

        var grant = form.GetValueOrDefault("grant_type");
        if (grant == "urn:ietf:params:oauth:grant-type:device_code")
        {
            DeviceCodePollCount++;
            if (form.GetValueOrDefault("device_code") != DeviceCodeValue || form.GetValueOrDefault("client_id") != AppClientId)
            {
                return Json(HttpStatusCode.BadRequest, new { error = "invalid_grant" });
            }

            if (SlowDownNext)
            {
                SlowDownNext = false;
                return Json(HttpStatusCode.BadRequest, new { error = "slow_down" });
            }

            if (DenyDevice)
            {
                return Json(HttpStatusCode.BadRequest, new { error = "access_denied" });
            }

            if (ExpireDevice)
            {
                return Json(HttpStatusCode.BadRequest, new { error = "expired_token" });
            }

            if (!_deviceApproved)
            {
                return Json(HttpStatusCode.BadRequest, new { error = "authorization_pending" });
            }

            _deviceApproved = false;
            var linkToken = "link-" + Base64Url.EncodeToString(RandomNumberGenerator.GetBytes(12));
            _linkTokens[linkToken] = _clock.GetUtcNow().AddMinutes(5);
            return Json(HttpStatusCode.OK, new { access_token = linkToken, token_type = "Bearer", expires_in = 300, scope = "servers:link" });
        }

        if (grant == "client_credentials")
        {
            if (form.GetValueOrDefault("scope") != "server")
            {
                return Json(HttpStatusCode.BadRequest, new { error = "invalid_scope" });
            }

            if (!CheckAssertion(form, out var server))
            {
                return Json(HttpStatusCode.Unauthorized, new { error = "invalid_client" });
            }

            var token = "srvtok-" + Base64Url.EncodeToString(RandomNumberGenerator.GetBytes(16));
            _serverTokens[token] = (server!.ClientId, _clock.GetUtcNow().AddMinutes(15));
            return Json(HttpStatusCode.OK, new { access_token = token, token_type = "Bearer", expires_in = 900, scope = "server" });
        }

        return Json(HttpStatusCode.BadRequest, new { error = "unsupported_grant_type" });
    }

    private HttpResponseMessage PushedRequest(Dictionary<string, string> form)
    {
        if (!CheckAssertion(form, out _))
        {
            return Json(HttpStatusCode.Unauthorized, new { error = "invalid_client" });
        }

        if (form.GetValueOrDefault("code_challenge_method") != "S256" || string.IsNullOrEmpty(form.GetValueOrDefault("state")) || string.IsNullOrEmpty(form.GetValueOrDefault("nonce")))
        {
            return Json(HttpStatusCode.BadRequest, new { error = "invalid_request" });
        }

        return Json(HttpStatusCode.Created, new { request_uri = "urn:ietf:params:oauth:request_uri:" + Guid.NewGuid().ToString("N"), expires_in = 60 });
    }

    /// <summary>The contract's exact rules for a server's client assertion (3.3). Records why one is refused.</summary>
    private bool CheckAssertion(Dictionary<string, string> form, out FakeServer? server)
    {
        server = null;
        var clientId = form.GetValueOrDefault("client_id");
        if (form.GetValueOrDefault("client_assertion_type") != "urn:ietf:params:oauth:client-assertion-type:jwt-bearer")
        {
            return Refuse("wrong_assertion_type");
        }

        var parts = (form.GetValueOrDefault("client_assertion") ?? string.Empty).Split('.');
        if (parts.Length != 3 || clientId is null)
        {
            return Refuse("malformed");
        }

        JsonObject header;
        JsonObject payload;
        try
        {
            header = JsonNode.Parse(Base64Url.DecodeFromChars(parts[0]))!.AsObject();
            payload = JsonNode.Parse(Base64Url.DecodeFromChars(parts[1]))!.AsObject();
        }
        catch (Exception ex) when (ex is JsonException or FormatException or InvalidOperationException)
        {
            return Refuse("malformed");
        }

        if (!_servers.TryGetValue(clientId, out var found))
        {
            return Refuse("unknown_client");
        }

        if ((string?)header["typ"] != "client-authentication+jwt" || (string?)header["alg"] != "ES256")
        {
            return Refuse("wrong_typ");
        }

        if ((string?)payload["aud"] != Issuer.AbsoluteUri)
        {
            return Refuse("wrong_aud");
        }

        if ((string?)payload["iss"] != clientId || (string?)payload["sub"] != clientId)
        {
            return Refuse("wrong_iss_sub");
        }

        var now = _clock.GetUtcNow().ToUnixTimeSeconds();
        if (payload["iat"] is null || payload["exp"] is null)
        {
            return Refuse("missing_times");
        }

        var iat = (long)payload["iat"]!;
        var exp = (long)payload["exp"]!;
        if (exp - iat > 300 || exp - now > 300)
        {
            return Refuse("exp_too_long");
        }

        if (exp <= now)
        {
            return Refuse("expired");
        }

        if (iat > now + 60)
        {
            return Refuse("iat_in_future");
        }

        var jti = (string?)payload["jti"];
        if (string.IsNullOrEmpty(jti))
        {
            return Refuse("missing_jti");
        }

        var signature = Base64Url.DecodeFromChars(parts[2]);
        if (!found.PublicKey.VerifyData(Encoding.ASCII.GetBytes(parts[0] + "." + parts[1]), signature, HashAlgorithmName.SHA256))
        {
            return Refuse("bad_signature");
        }

        // The jti is spent only by an assertion that was otherwise good, so a refused one does not use it up.
        if (!_usedJti.Add(clientId + ":" + jti))
        {
            return Refuse("jti_reused");
        }

        server = found;
        return true;

        bool Refuse(string reason)
        {
            AssertionRejections.Add(reason);
            return false;
        }
    }

    private HttpResponseMessage Register(HttpRequestMessage request, string? body)
    {
        var bearer = request.Headers.Authorization?.Parameter;
        if (bearer is null || !_linkTokens.TryGetValue(bearer, out var expires) || expires <= _clock.GetUtcNow())
        {
            return Json(HttpStatusCode.Unauthorized, new { error = "unauthorized" });
        }

        if (AppUnavailable)
        {
            return Json(HttpStatusCode.Forbidden, new { error = "app_unavailable" });
        }

        if (RegistrationFailuresBeforeSuccess > 0)
        {
            RegistrationFailuresBeforeSuccess--;
            return Json(HttpStatusCode.ServiceUnavailable, new { error = "temporarily_unavailable" });
        }

        JsonObject? json;
        try
        {
            json = JsonNode.Parse(body ?? string.Empty)?.AsObject();
        }
        catch (JsonException)
        {
            json = null;
        }

        if (json is null)
        {
            return Json(HttpStatusCode.BadRequest, new { error = "bad_request" });
        }

        if (RefuseNextRegistrationWith is { } refusal)
        {
            RefuseNextRegistrationWith = null;
            return Json(HttpStatusCode.BadRequest, new { error = refusal });
        }

        var name = (string?)json["name"];
        if (string.IsNullOrWhiteSpace(name) || name.Length > 60)
        {
            return Json(HttpStatusCode.BadRequest, new { error = "bad_name" });
        }

        if (((string?)json["appVersion"])?.Length > 32)
        {
            return Json(HttpStatusCode.BadRequest, new { error = "bad_request" });
        }

        if (!TryReadKey(json["publicKey"], out var key))
        {
            return Json(HttpStatusCode.BadRequest, new { error = "bad_key" });
        }

        if (PlanRequired)
        {
            key.Dispose();
            return Json(HttpStatusCode.PaymentRequired, new { error = "plan_required", subscribeUrl = SubscribeUrl });
        }

        if (_servers.Count >= ServerLimit)
        {
            key.Dispose();
            return Json(HttpStatusCode.Conflict, new { error = "server_limit", limit = ServerLimit });
        }

        _linkTokens.Remove(bearer);
        var clientId = "srv_" + Base64Url.EncodeToString(RandomNumberGenerator.GetBytes(20))[..26];
        var hostname = Base64Url.EncodeToString(RandomNumberGenerator.GetBytes(8)).ToLowerInvariant().Replace('-', 'x').Replace('_', 'y')[..10] + ".library.localtest.me";
        var server = new FakeServer
        {
            ServerId = Guid.NewGuid().ToString("D"),
            ClientId = clientId,
            Hostname = hostname,
            Name = name,
            PublicKey = key,
            ShowOwnerName = (bool?)json["showOwnerName"] ?? false,
            RedirectUris = json["redirectUris"] is JsonArray array ? array.Select(item => (string)item!).ToList() : [],
        };
        _servers[clientId] = server;
        LastRegisteredClientId = clientId;
        LastRegisteredHostname = hostname;
        return Json(HttpStatusCode.Created, new
        {
            serverId = server.ServerId,
            clientId,
            address = new { hostname, publicUrl = (string?)null, mode = "off" },
            planProof = ProofFor(server),
            redirectUris = server.RedirectUris.Prepend($"https://{hostname}/auth/tuvima/callback").ToArray(),
        });
    }

    private HttpResponseMessage Me(HttpRequestMessage request, Uri uri, string? body)
    {
        var bearer = request.Headers.Authorization?.Parameter;
        if (bearer is null || !_serverTokens.TryGetValue(bearer, out var token) || token.Expires <= _clock.GetUtcNow() || !_servers.TryGetValue(token.ClientId, out var server))
        {
            return Json(HttpStatusCode.Unauthorized, new { error = "invalid_token" });
        }

        var tail = uri.AbsolutePath["/api/servers/me".Length..].Trim('/');
        var method = request.Method.Method;
        JsonObject? json = null;
        if (!string.IsNullOrEmpty(body))
        {
            try
            {
                json = JsonNode.Parse(body)?.AsObject();
            }
            catch (JsonException)
            {
                return Json(HttpStatusCode.BadRequest, new { error = "bad_request" });
            }
        }

        switch (method, tail)
        {
            case ("GET", ""):
                return Json(HttpStatusCode.OK, new
                {
                    serverId = server.ServerId,
                    clientId = server.ClientId,
                    name = server.Name,
                    showOwnerName = server.ShowOwnerName,
                    status = server.SuspendedReason is null ? "linked" : "suspended",
                    suspendedReason = server.SuspendedReason,
                    address = new { hostname = server.Hostname, publicUrl = (string?)null, mode = "off" },
                    redirectUris = server.RedirectUris,
                });
            case ("PATCH", ""):
                if (json?["name"] is { } name)
                {
                    var text = (string?)name;
                    if (string.IsNullOrWhiteSpace(text) || text.Length > 60)
                    {
                        return Json(HttpStatusCode.BadRequest, new { error = "bad_name" });
                    }

                    server.Name = text;
                }

                if (json?["showOwnerName"] is { } show)
                {
                    server.ShowOwnerName = (bool)show;
                }

                if (json?["redirectUris"] is JsonArray uris)
                {
                    var list = uris.Select(item => (string?)item ?? string.Empty).ToList();
                    if (list.Count > 5 || list.Any(item => !item.EndsWith("/auth/tuvima/callback", StringComparison.Ordinal) || item.Length > 300))
                    {
                        return Json(HttpStatusCode.BadRequest, new { error = "bad_redirect" });
                    }

                    server.RedirectUris = list;
                }

                return Empty(HttpStatusCode.NoContent);
            case ("DELETE", ""):
                _servers.Remove(server.ClientId);
                return Empty(HttpStatusCode.NoContent);
            case ("POST", "keys"):
                if (RefuseNextKeyRotation || !TryReadKey(json?["publicKey"], out var next))
                {
                    RefuseNextKeyRotation = false;
                    return Json(HttpStatusCode.BadRequest, new { error = "bad_key" });
                }

                server.PublicKey.Dispose();
                server.PublicKey = next;
                return Empty(HttpStatusCode.NoContent);
            case ("GET", "plan-proof"):
                return server.SuspendedReason is { } reason
                    ? Json(HttpStatusCode.Forbidden, new { error = "suspended", reason })
                    : Json(HttpStatusCode.OK, new { planProof = ProofFor(server) });
            case ("GET", "changes"):
                return Changes(uri);
            default:
                if (method == "PUT" && tail.StartsWith("people/", StringComparison.Ordinal))
                {
                    var personName = (string?)json?["name"];
                    return string.IsNullOrWhiteSpace(personName) || personName.Length > 40
                        ? Json(HttpStatusCode.BadRequest, new { error = "bad_name" })
                        : Empty(HttpStatusCode.NoContent);
                }

                return Json(HttpStatusCode.NotFound, new { error = "not_found" });
        }
    }

    private static bool TryReadKey(JsonNode? node, out ECDsa key)
    {
        key = null!;
        if (node is not JsonObject jwk
            || (string?)jwk["kty"] != "EC" || (string?)jwk["crv"] != "P-256"
            || (string?)jwk["x"] is not { } x || (string?)jwk["y"] is not { } y)
        {
            return false;
        }

        try
        {
            key = ECDsa.Create(new ECParameters
            {
                Curve = ECCurve.NamedCurves.nistP256,
                Q = new ECPoint { X = Base64Url.DecodeFromChars(x), Y = Base64Url.DecodeFromChars(y) },
            });
            return true;
        }
        catch (Exception ex) when (ex is CryptographicException or FormatException or ArgumentException)
        {
            return false;
        }
    }

    private static HttpResponseMessage Json(HttpStatusCode status, object body) =>
        new(status) { Content = new StringContent(JsonSerializer.Serialize(body, JsonSerializerOptions.Web), Encoding.UTF8, "application/json") };

    private static HttpResponseMessage Empty(HttpStatusCode status) => new(status);
}

/// <summary>An <see cref="IHttpClientFactory"/> that hands out clients over one message handler (the fake, or a spy).</summary>
public sealed class HandlerHttpClientFactory(HttpMessageHandler handler) : IHttpClientFactory
{
    public HttpClient CreateClient(string name) => new(handler, disposeHandler: false) { Timeout = TimeSpan.FromSeconds(10) };
}

/// <summary>A clock tests move by hand.</summary>
public sealed class ManualTestClock(DateTimeOffset start) : TimeProvider
{
    private DateTimeOffset _now = start;

    public override DateTimeOffset GetUtcNow() => _now;

    public void Advance(TimeSpan by) => _now += by;
}

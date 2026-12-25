using System.Net.Http.Json;
using System.Text.Json;
using MediaEngine.AI.Connections;
using MediaEngine.Contracts.Details;
using MediaEngine.Storage;

namespace MediaEngine.Application.Enrichment.WorldDrafts;

/// <summary>Development fixture for Checkpoint B. No sockets, model runtime or secret store.
/// Bind one test author and explicitly listed libraries to an operator-provided, synthetic evidence set.</summary>
internal sealed class WorldDraftSimulation : IWorldDraftSimulation
{
    internal sealed record Fixture(Guid Author, Guid Library, string Default, long MonthlyMicros, DateTimeOffset Tested,
        GrantedConnection[] Evidence, long Generation = 1, bool LocalOnly = false, bool Enabled = true,
        string? Unverified = null, string? SmallContext = null, int DelayMs = 0, string? Failure = null,
        Guid[]? AdditionalLibraries = null);
    private readonly Fixture _fixture;
    internal static readonly string[] Connections = ["builtin", "Unsloth", "LM Studio", "OpenAI", "Claude", "Gemini"];

    public WorldDraftSimulation(Fixture fixture) => _fixture = fixture;

    public static WorldDraftSimulation Load(string path)
    {
        using var file = File.OpenRead(path);
        if (file.Length > 1048576)
        {
            throw new InvalidDataException("Oversized World simulation.");
        }

        var config = JsonSerializer.Deserialize<Fixture>(file) ?? throw new InvalidDataException("Invalid World simulation.");
        if (config.Author == Guid.Empty || config.Library == Guid.Empty || !Connections.Contains(config.Default) ||
            config.MonthlyMicros is < 0 or > 1000000000 || config.Evidence == null)
        {
            throw new InvalidDataException("Invalid World simulation scope.");
        }

        // The signed-in harness cannot enable the earlier hosted accounting doubles.
        return new(config with { LocalOnly = true });
    }

    public DraftAccess? Access(Guid owner, Guid library)
    {
        if (!_fixture.Enabled || owner != _fixture.Author || library == Guid.Empty ||
            library != _fixture.Library && _fixture.AdditionalLibraries?.Contains(library) != true)
        {
            return null;
        }

        var capabilities = Connections.Where(id => !_fixture.LocalOnly || LocalRoutes.Contains(id)).Select(id =>
        {
            var tariff = HostedTariff.Catalog.FirstOrDefault(x => x.Provider == id);
            var destination = tariff != null ? Destination.Hosted : id == "builtin" ? Destination.BuiltIn : Destination.LocalServer;
            var binding = new DraftBinding(destination, id, tariff?.Model ?? "simulated-text", id, _fixture.Generation,
                id == _fixture.SmallContext ? 4096 : 16384, tariff?.Provider, owner.ToString(), WorldDraftPacket.Version);
            return new DraftCapability(binding, _fixture.Tested, id == _fixture.Unverified ? "Unverified" : null);
        }).ToArray();
        return new(_fixture.Default, _fixture.Generation, _fixture.MonthlyMicros, capabilities);
    }

    internal static readonly string[] LocalRoutes = ["builtin", "Unsloth", "LM Studio"];

    public IReadOnlyList<GrantedConnection> Evidence(WorldFile file) => _fixture.Evidence.Where(g => g.Asset == file.Asset).ToArray();

    internal WorldDraftView? Inspect(Guid owner, DateTimeOffset now)
    {
        var access = Access(owner, _fixture.Library);
        return access == null ? null : new("Capabilities", Default: access.Default,
            Routes: access.Capabilities.Select(x => WorldDraftService.Describe(x, access, owner, now)).ToArray());
    }

    internal async Task<bool> CheckAsync(Guid owner, string route, DateTimeOffset now, CancellationToken ct)
    {
        var access = Access(owner, _fixture.Library);
        var capability = access?.Capabilities.SingleOrDefault(x => x.Binding.Connection == route);
        if (capability == null || !LocalRoutes.Contains(route) ||
            WorldDraftService.Describe(capability, access!, owner, now).Availability != "Ready")
        {
            return false;
        }

        // A compatibility probe cannot promote an unknown model or read the user's evidence.
        var input = JsonSerializer.SerializeToElement(new
        {
            version = WorldDraftPacket.Version,
            work = "work1",
            continuity = "continuity1",
            newEntries = true,
            sources = new[] { new { evidence = "s1", statement = "Ari protects Pip.", subject = "individual", relation = "Protects", target = "dragon", role = "none" } }
        });
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(TimeSpan.FromSeconds(90));
        try
        {
            var reply = await SimulateAsync(capability.Binding, Guid.NewGuid(), new(input, null), timeout.Token);
            return reply.Value is JsonElement result && result.TryGetProperty("rows", out var rows) &&
                rows.GetArrayLength() == 1 && rows[0].GetProperty("evidence").GetString() == "s1" &&
                rows[0].GetProperty("relation").GetString() == "Protects";
        }
        catch (Exception ex) when (ex is OperationCanceledException or TimeoutException or InvalidOperationException or JsonException or KeyNotFoundException)
        {
            return false;
        }
    }

    public async Task<HostedReply> SimulateAsync(DraftBinding binding, Guid attempt, DraftDelivery delivery, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        if (_fixture.LocalOnly && (!LocalRoutes.Contains(binding.Connection) || delivery.Prepared != null))
        {
            throw new InvalidOperationException();
        }

        await Task.Delay(Math.Clamp(_fixture.DelayMs, 0, 95_000), ct);
        if (_fixture.Failure == "Unknown")
        {
            throw new TimeoutException();
        }

        if (_fixture.Failure == "Invalid")
        {
            return new(JsonSerializer.SerializeToElement(new { invalid = true }), 0, 0);
        }

        var candidates = delivery.Input.GetProperty("sources").EnumerateArray()
            .Where(x => !x.GetProperty("statement").GetString()!.StartsWith("[empty]", StringComparison.Ordinal))
            .Select(x => new
            {
                evidence = x.GetProperty("evidence"),
                subject = x.GetProperty("subject"),
                relation = x.GetProperty("relation"),
                target = x.GetProperty("target"),
                role = x.GetProperty("role")
            }).ToArray();
        var response = JsonSerializer.SerializeToElement(new { version = WorldDraftPacket.Version, work = "work1", continuity = "continuity1", rows = candidates });
        if (binding.Destination == Destination.LocalServer)
        {
            var local = new LmStudioClient(() => new OfflineReply(binding, response.GetRawText(), _fixture.Failure));
            var parsed = await local.GenerateAsync("http://127.0.0.1", null, binding.Model, binding.Connection == "Unsloth",
                WorldDraftPacket.Instruction, delivery.Input, WorldDraftPacket.Schema, () => Task.FromResult(true), ct, DraftContract.MaxOutput);
            return new(parsed, 32, 5);
        }
        if (delivery.Prepared == null)
        {
            return new(response, 32, 5);
        }

        using var client = new HostedAiClient(new OfflineReply(binding, response.GetRawText()));
        return await client.GenerateAsync(delivery.Prepared, "fixture-only", ct);
    }

    private sealed class OfflineReply(DraftBinding binding, string text, string? failure = null) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var model = failure == "Unloaded" ? "another-model" : binding.Model;
            var usage = new { input_tokens = 32, output_tokens = 5 };
            object envelope = binding.Destination == Destination.LocalServer ? request.RequestUri!.AbsolutePath switch
            {
                "/api/v1/models" => new { models = new[] { new { type = "llm", loaded_instances = new[] { new { id = model } } } } },
                "/v1/models" => new { data = new[] { new { id = model, owned_by = "llamacpp" } } },
                "/v1/chat/completions" when failure == "MissingChoices" => new { model },
                "/v1/chat/completions" when failure == "MissingContent" => new { model, choices = new[] { new { finish_reason = "stop", message = new { } } } },
                "/v1/chat/completions" when failure == "Refused" => new { model, choices = new[] { new { finish_reason = "stop", message = new { refusal = "Denied" } } } },
                "/v1/chat/completions" => new { model, choices = new[] { new { finish_reason = "stop", message = new { content = text } } } },
                _ => throw new InvalidOperationException()
            } : binding.Provider switch
            {
                "OpenAI" => new { model, status = "completed", output = new[] { new { type = "message", content = new[] { new { type = "output_text", text } } } }, usage },
                "Claude" => new { model, stop_reason = "end_turn", content = new[] { new { type = "text", text } }, usage },
                "Gemini" => new
                {
                    modelVersion = model,
                    candidates = new[] { new { finishReason = "STOP", content = new { parts = new[] { new { text } } } } },
                    usageMetadata = new { promptTokenCount = 32, totalTokenCount = 37 }
                },
                _ => throw new InvalidOperationException()
            };
            return Task.FromResult(new HttpResponseMessage { Content = JsonContent.Create(envelope) });
        }
    }
}

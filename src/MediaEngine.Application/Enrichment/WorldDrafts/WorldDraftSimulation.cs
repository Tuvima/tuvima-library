using System.Net.Http.Json;
using System.Text.Json;
using MediaEngine.AI.Connections;
using MediaEngine.Storage;

namespace MediaEngine.Application.Enrichment.WorldDrafts;

/// <summary>Development fixture for Checkpoint B. No sockets, model runtime or secret store.
/// Bind exactly one test author and library to an operator-provided, synthetic evidence set.</summary>
internal sealed class WorldDraftSimulation : IWorldDraftSimulation
{
    internal sealed record Fixture(Guid Author, Guid Library, string Default, long MonthlyMicros, DateTimeOffset Tested,
        GrantedConnection[] Evidence, long Generation = 1);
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

        return new(config);
    }

    public DraftAccess? Access(Guid owner, Guid library)
    {
        if (owner != _fixture.Author || library != _fixture.Library)
        {
            return null;
        }

        var capabilities = Connections.Select(id =>
        {
            var tariff = HostedTariff.Catalog.FirstOrDefault(x => x.Provider == id);
            var destination = tariff != null ? Destination.Hosted : id == "builtin" ? Destination.BuiltIn : Destination.LocalServer;
            var binding = new DraftBinding(destination, id, tariff?.Model ?? "simulated-text", id, _fixture.Generation,
                16384, tariff?.Provider, owner.ToString(), WorldDraftPacket.Version);
            return new DraftCapability(binding, _fixture.Tested, null);
        }).ToArray();
        return new(_fixture.Default, _fixture.Generation, _fixture.MonthlyMicros, capabilities);
    }

    public IReadOnlyList<GrantedConnection> Evidence(WorldFile file) => _fixture.Evidence.Where(g => g.Asset == file.Asset).ToArray();

    public async Task<HostedReply> SimulateAsync(DraftBinding binding, Guid attempt, DraftDelivery delivery, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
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
            var local = new LmStudioClient(() => new OfflineReply(binding, response.GetRawText()));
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

    private sealed class OfflineReply(DraftBinding binding, string text) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var model = binding.Model;
            var usage = new { input_tokens = 32, output_tokens = 5 };
            object envelope = binding.Destination == Destination.LocalServer ? request.RequestUri!.AbsolutePath switch
            {
                "/api/v1/models" => new { models = new[] { new { type = "llm", loaded_instances = new[] { new { id = model } } } } },
                "/v1/models" => new { data = new[] { new { id = model, owned_by = "llamacpp" } } },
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

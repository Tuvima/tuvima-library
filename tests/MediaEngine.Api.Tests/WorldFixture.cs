using System.Text.Json;
using MediaEngine.Application.Enrichment.WorldDrafts;
using MediaEngine.Domain.Aggregates;
using MediaEngine.Storage;

namespace MediaEngine.Api.Tests;

internal sealed class WorldFixture
{
    public static readonly DateTimeOffset Now = DateTimeOffset.UtcNow;
    public const string Marker = "M8_PRIVATE_90210";
    public Guid Holden { get; } = Guid.NewGuid();
    public Guid Ship { get; } = Guid.NewGuid();
    public Guid Alias { get; } = Guid.NewGuid();
    public WorldSnapshot World { get; }

    public WorldFixture(bool shared = false)
    {
        var scope = new WorldScope(Profile.SeedProfileId, Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(),
            Guid.NewGuid(), "en", 1, 2, 3, shared);
        WorldSource Source(DraftField field, string text, Guid? subject, string value) =>
            new(Guid.NewGuid(), scope.Work, scope.Edition, scope.Continuity, field, text, DateTimeOffset.MaxValue,
                true, true, true, true, true, true, subject, "Canterbury", value);

        var entry = Source(DraftField.Entry, "Canterbury is a ship", Ship, "ship");
        WorldSource[] sources = [
            entry,
            Source(DraftField.Role, "Holden is executive officer aboard Canterbury", Holden, "executive_officer"),
            Source(DraftField.Introduction, "The Canterbury is an ice hauler.", Ship, "The Canterbury is an ice hauler."),
            Source(DraftField.Event, "A mention only", Alias, "mention"),
            entry with { Id = Guid.NewGuid(), Statement = Marker, Public = false },
            entry with { Id = Guid.NewGuid(), Statement = Marker, External = false, Local = false },
            entry with { Id = Guid.NewGuid(), Statement = Marker, Continuity = Guid.NewGuid() },
            entry with { Id = Guid.NewGuid(), Statement = Marker, Work = Guid.NewGuid() },
            entry with { Id = Guid.NewGuid(), Statement = Marker, Edition = Guid.NewGuid() },
            entry with { Id = Guid.NewGuid(), Statement = Marker, Expires = DateTimeOffset.MinValue },
            entry with { Id = Guid.NewGuid(), Statement = Marker, Display = false },
            entry with { Id = Guid.NewGuid(), Statement = Marker, Retain = false }
        ];
        World = new(scope, Enum.GetValues<DraftField>(), [
            new(Ship, "ship", "Canterbury", scope.Continuity),
            new(Holden, "character", "James Holden", scope.Continuity),
            new(Alias, "ship", "The Canterbury", scope.Continuity),
            new(Guid.NewGuid(), "ship", "Canterbury", Guid.NewGuid())
        ], sources, true, shared);
    }

    public const string Json = """
        {"schemaVersion":1,"workRef":"work1","continuityRef":"continuity1",
        "entries":[{"ref":"new1","kind":"ship","name":"Canterbury","evidence":["source1"]}],
        "assertions":[{"subject":"item2","object":"new1","predicate":"crew_member_of","role":"executive_officer","evidence":["source2"]}],
        "introductions":[{"subject":"new1","language":"en","text":"The Canterbury is an ice hauler.","evidence":["source3"]}],
        "events":[{"subject":"new1","text":"Departed at noon","evidence":["source4"]}],"unresolved":[]}
        """;
    public static JsonElement Result(string json = Json) => JsonSerializer.Deserialize<JsonElement>(json);
    public static JsonElement Empty => Result("""
        {"schemaVersion":1,"workRef":"work1","continuityRef":"continuity1","entries":[],"assertions":[],"introductions":[],"events":[],"unresolved":[]}
        """);
    public DraftPacket Packet => DraftContract.Project(World, Destination.LocalServer, Now, 12288)!;
    public DraftChanges Changes => DraftContract.Read(Packet, Result())!;
    public DraftRequest Request(DraftBinding? binding = null, long payer = 0, DateTimeOffset? now = null)
    {
        var time = now ?? Now;
        binding ??= new(Destination.BuiltIn, "builtin", "demo", "test", 1, 16384);
        var capability = DraftCapability.Probe(binding, time, Packet, Result(Json.Replace("Departed at noon", "mention")), Empty, Result(Json.Replace("source1", "invented")));
        Assert.Null(capability.Failure);
        return new(World, binding, capability, binding, Guid.NewGuid(), payer, time.AddHours(1), Background: World.Scope.Shared);
    }
}

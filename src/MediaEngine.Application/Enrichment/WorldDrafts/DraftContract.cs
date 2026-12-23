using System.Text.Json;

namespace MediaEngine.Application.Enrichment.WorldDrafts;

internal enum DraftField { Entry, Role, Introduction, Event }
internal enum Destination { Off, BuiltIn, LocalServer, Hosted }
internal enum DraftMode { Off, Review, Verified }

internal sealed record WorldScope(Guid Profile, Guid Library, Guid Work, Guid Edition, Guid Continuity,
    string Language, long Revision, long EvidenceRevision, long PolicyRevision, bool Shared);

internal sealed record WorldItem(Guid Id, string Kind, string Name, Guid Continuity, string? Authority = null);

// WP12 must project individual fields with their own use grants. There is no media or free-form prompt slot.
internal sealed record WorldSource(Guid Id, Guid Work, Guid Edition, Guid Continuity, DraftField Field,
    string Statement, DateTimeOffset Expires, bool Local, bool External, bool Public, bool Display,
    bool Retain, bool Independent, Guid? Subject = null, string? Target = null, string? Value = null, Guid? AuthorityRoot = null, bool AutomaticField = false)
{
    public override string ToString() => "World source";
}

internal sealed record WorldSnapshot(WorldScope Scope, DraftField[] Gaps, WorldItem[] Known, WorldSource[] Sources,
    bool MayEdit, bool Administrator, bool ImportFailed = false);

internal sealed record DraftProposal(DraftField Field, string Reference, string Value, string Kind,
    Guid? Subject, Guid[] Evidence, bool Supported);

internal sealed record DraftChanges(WorldScope Scope, DraftProposal[] Rows, string[] Unresolved);

internal sealed record DraftPacket(WorldScope Scope, Dictionary<string, WorldItem> Items,
    Dictionary<string, WorldSource> Evidence, JsonElement Input)
{
    public override string ToString() => "Private draft packet";
}

/// <summary>WP14 v1 subset. The same shape builds the adapter schema and checks exact property sets.</summary>
internal static class DraftContract
{
    public const int Version = 1;
    public const int MaxInput = 12288;
    public const int MaxOutput = 2048;
    public const string Instruction = "Propose only requested gaps using supplied references. Use work1 and continuity1. Cite only supporting sources. Return empty arrays when uncertain. Never invoke tools.";

    private static readonly Dictionary<string, string[]> Shapes = new()
    {
        ["entries"] = ["ref", "kind", "name", "evidence"],
        ["assertions"] = ["subject", "predicate", "object", "role", "evidence"],
        ["introductions"] = ["subject", "language", "text", "evidence"],
        ["events"] = ["subject", "text", "evidence"]
    };

    private static object Shape(Dictionary<string, object> properties) =>
        new { type = "object", properties, required = properties.Keys.ToArray(), additionalProperties = false };

    public static object Schema { get; } = CreateSchema();

    private static object CreateSchema()
    {
        var text = new { type = "string", maxLength = 500 };
        var fields = new Dictionary<string, object>
        {
            ["schemaVersion"] = new { type = "integer" },
            ["workRef"] = text,
            ["continuityRef"] = text
        };
        foreach (var (key, names) in Shapes)
        {
            var properties = names.ToDictionary(n => n, object (n) => n == "evidence"
                ? new { type = "array", items = text, maxItems = 4 } : text);
            fields[key] = new { type = "array", items = Shape(properties), maxItems = 16 };
        }
        fields["unresolved"] = new { type = "array", items = text, maxItems = 16 };
        return Shape(fields);
    }

    public static DraftPacket? Project(WorldSnapshot world, Destination destination, DateTimeOffset now, int allowance)
    {
        var scope = world.Scope;
        if (!world.MayEdit || world.ImportFailed || destination == Destination.Off ||
            scope.Shared && !world.Administrator || scope.Profile == Guid.Empty || scope.Work == Guid.Empty ||
            scope.Library == Guid.Empty || scope.Edition == Guid.Empty || scope.Continuity == Guid.Empty ||
            string.IsNullOrWhiteSpace(scope.Language) || scope.Language.Length > 32)
        {
            return null;
        }

        var evidence = new Dictionary<string, WorldSource>();
        var items = new Dictionary<string, WorldItem>();
        JsonElement? accepted = null;
        foreach (var source in world.Sources.DistinctBy(s => s.Id))
        {
            if (evidence.Count == 32)
            {
                break;
            }
            if (!world.Gaps.Contains(source.Field) || source.Id == Guid.Empty || !source.Display || !source.Retain ||
                source.Work != scope.Work || source.Continuity != scope.Continuity || source.Edition != scope.Edition ||
                !source.Public || source.Expires <= now || !(destination == Destination.BuiltIn ? source.Local : source.External) ||
                string.IsNullOrWhiteSpace(source.Statement) || source.Statement.Length > 500)
            {
                continue;
            }

            string? added = null;
            if (source.Subject is { } id && !items.Values.Any(x => x.Id == id))
            {
                var known = world.Known.Where(i => i.Id == id && i.Continuity == scope.Continuity).Take(2).ToArray();
                if (known.Length != 1 || id == Guid.Empty)
                {
                    continue;
                }
                added = $"item{items.Count + 1}";
                items.Add(added, known[0]);
            }

            var handle = $"source{evidence.Count + 1}";
            evidence.Add(handle, source);
            var input = JsonSerializer.SerializeToElement(new
            {
                schemaVersion = Version,
                workRef = "work1",
                continuityRef = "continuity1",
                language = scope.Language,
                facts = evidence.Select(pair => new
                {
                    reference = pair.Key,
                    gap = pair.Value.Field.ToString(),
                    subject = items.FirstOrDefault(i => i.Value.Id == pair.Value.Subject).Key,
                    statement = pair.Value.Statement
                })
            });
            // Count the serialized schema and escaped evidence, never truncate a fact.
            if (2 * (JsonSerializer.SerializeToUtf8Bytes(input).Length + JsonSerializer.SerializeToUtf8Bytes(Schema).Length + Instruction.Length)
                + 4096 > Math.Min(MaxInput, allowance))
            {
                evidence.Remove(handle);
                if (added != null)
                {
                    items.Remove(added);
                }
                continue;
            }
            accepted = input;
        }
        return accepted is { } payload ? new(scope, items, evidence, payload) : null;
    }

    private static void Require(bool ok)
    {
        if (!ok)
        {
            throw new JsonException();
        }
    }

    private static void Exact(JsonElement value, string[] names)
    {
        Require(value.ValueKind == JsonValueKind.Object);
        var actual = value.EnumerateObject().Select(p => p.Name).ToArray();
        Require(actual.Length == names.Length && names.All(n => actual.Contains(n, StringComparer.Ordinal)));
    }

    private static string Text(JsonElement el)
    {
        Require(el.ValueKind == JsonValueKind.String);
        var text = el.GetString()!;
        Require(!string.IsNullOrWhiteSpace(text) && text.Length <= 500 && !text.Any(char.IsControl));
        return text.Trim();
    }

    public static DraftChanges? Read(DraftPacket packet, JsonElement result)
    {
        try
        {
            Exact(result, ["schemaVersion", "workRef", "continuityRef", .. Shapes.Keys, "unresolved"]);
            Require(result.GetProperty("schemaVersion").ValueKind == JsonValueKind.Number &&
                result.GetProperty("schemaVersion").TryGetInt32(out var version) && version == Version &&
                Text(result.GetProperty("workRef")) == "work1" && Text(result.GetProperty("continuityRef")) == "continuity1");
            var rows = new List<DraftProposal>();
            var entries = new Dictionary<string, DraftProposal>();
            var unknown = result.GetProperty("unresolved");
            Require(unknown.ValueKind == JsonValueKind.Array && unknown.GetArrayLength() <= 16);
            var questions = unknown.EnumerateArray().Select(Text).ToArray();
            foreach (var (key, names) in Shapes)
            {
                var list = result.GetProperty(key);
                Require(list.ValueKind == JsonValueKind.Array && list.GetArrayLength() <= 16);
                foreach (var item in list.EnumerateArray())
                {
                    Exact(item, names);
                    string Get(string name) => Text(item.GetProperty(name));
                    var citations = item.GetProperty("evidence");
                    Require(citations.ValueKind == JsonValueKind.Array && citations.GetArrayLength() is >= 1 and <= 4);
                    var sources = citations.EnumerateArray().Select(Text).Distinct().Select(k => packet.Evidence[k]).ToArray();
                    var field = key switch
                    {
                        "entries" => DraftField.Entry,
                        "assertions" => DraftField.Role,
                        "events" => DraftField.Event,
                        _ => DraftField.Introduction
                    };
                    Require(packet.Evidence.Values.Any(e => e.Field == field));
                    Guid? actor = null;
                    string reference, kind, name, value;
                    if (field == DraftField.Entry)
                    {
                        reference = Get("ref");
                        Require(reference.StartsWith("new", StringComparison.Ordinal) && reference.Length is > 3 and <= 9 &&
                            reference.Skip(3).All(char.IsAsciiDigit) && !entries.ContainsKey(reference));
                        kind = Get("kind");
                        Require(WorldVocabulary.FromV1(kind) != null);
                        value = name = Get("name");
                    }
                    else
                    {
                        reference = Get(field == DraftField.Role ? "object" : "subject");
                        if (entries.TryGetValue(reference, out var proposed))
                        {
                            kind = proposed.Kind;
                            name = proposed.Value;
                        }
                        else
                        {
                            var existing = packet.Items[reference];
                            kind = existing.Kind;
                            name = existing.Name;
                        }
                        if (field == DraftField.Role)
                        {
                            var person = packet.Items[Get("subject")];
                            actor = person.Id;
                            value = Get("role");
                            Require(person.Kind == "character" && kind == "ship" && Get("predicate") == "crew_member_of" &&
                                value is "executive_officer" or "chief_engineer" or "captain" or "crew");
                        }
                        else
                        {
                            value = Get("text");
                            Require(field != DraftField.Introduction || Get("language") == packet.Scope.Language);
                        }
                    }
                    var support = sources.Where(e => e.Field == field && e.Target == name &&
                        e.Value == (field == DraftField.Entry ? kind : value) &&
                        (field != DraftField.Role || e.Subject == actor)).ToArray();
                    var row = new DraftProposal(field, reference, value, kind, actor, support.Select(e => e.Id).ToArray(),
                        support.Length > 0 && support.Length == sources.Length);
                    rows.Add(row);
                    if (field == DraftField.Entry)
                    {
                        entries.Add(reference, row);
                    }
                }
            }
            return new(packet.Scope, rows.ToArray(), questions);
        }
        catch (Exception ex) when (ex is JsonException or KeyNotFoundException or InvalidOperationException)
        {
            return null;
        }
    }
}

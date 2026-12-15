using System.Buffers.Binary;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using MediaEngine.Contracts.Items;
using MediaEngine.Contracts.Persons;
using MediaEngine.Domain.Constants;
using MediaEngine.Domain.Contracts;
using MediaEngine.Domain.Services;
using MediaEngine.Storage.Contracts;
using MediaEngine.Storage.ReadServices;

namespace MediaEngine.Application.ReadServices;

public sealed class PersonEditorReadService
{
    private readonly IDatabaseConnection _db;
    private readonly IPersonRepository _persons;
    private readonly PersonEditorDataRepository _reads;

    public PersonEditorReadService(IDatabaseConnection db, IPersonRepository persons)
    {
        _db = db;
        _persons = persons;
        _reads = new PersonEditorDataRepository(db);
    }

    public async Task<PersonEditorStateResponse?> GetAsync(Guid personId, Guid? profileId, CancellationToken ct)
    {
        var person = await _persons.FindByIdAsync(personId, ct);
        if (person is null)
        {
            return null;
        }

        ct.ThrowIfCancellationRequested();
        var state = _reads.ReadState(personId);

        var history = _reads.ReadHistory(personId)
            .Select(row => new LibraryItemHistoryDto
            {
                Id = row.Id.ToString(),
                EntityId = personId,
                OccurredAt = DateTimeOffset.TryParse(row.OccurredAt, out var occurredAt) ? occurredAt : DateTimeOffset.UtcNow,
                EventType = row.ActionType,
                Label = FormatHistoryLabel(row.ActionType),
                Detail = row.Detail,
                Category = ClassifyHistory(row.ActionType),
                ActorLabel = row.ProfileId.HasValue ? "Library user" : "System",
            })
            .ToList();

        var displayOverrides = new Dictionary<string, string>(
            DeserializeStringMap(state?.DisplayOverridesJson),
            StringComparer.OrdinalIgnoreCase);
        var localTags = displayOverrides.TryGetValue("custom_tags", out var storedTags)
            ? LibraryTagCatalog.ParseDisplayValue(storedTags)
            : [];
        displayOverrides.Remove("custom_tags");

        return new PersonEditorStateResponse
        {
            PersonId = personId,
            BaselineName = person.Name,
            BaselineBiography = person.Biography,
            DisplayOverrides = displayOverrides,
            LocalTags = localTags,
            Revision = Revision(state?.DisplayOverridesJson),
            UpdatedAt = DateTimeOffset.TryParse(state?.UpdatedAt, out var updatedAt) ? updatedAt : null,
            History = history,
        };
    }

    public IReadOnlyDictionary<string, string> GetDisplayOverrides(Guid personId, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        return DeserializeStringMap(_reads.ReadDisplayOverridesJson(personId));
    }

    public Task<bool> LinkPersonAsync(Guid id, PersonMatchPreview preview, CancellationToken ct) =>
        _db.ExecuteWriteAsync((conn, tx, token) =>
        {
            token.ThrowIfCancellationRequested();
            if (!PersonEditorDataRepository.LinkUnmatchedPerson(conn, tx, id, preview.CreditedName, preview.Qid))
            {
                return false;
            }

            PersonEditorDataRepository.InsertManualOverrideActivity(conn, tx, SystemActionType.MetadataManualOverride,
                id, null, JsonSerializer.Serialize(new { wikidata_qid = preview.Qid, source = preview.Source }),
                $"Matched {preview.CreditedName} to {preview.Name} ({preview.Qid}).");
            return true;
        }, ct);

    public Task<PersonEditorWriteResult> SaveAsync(Guid personId, PersonEditorSaveRequest request, CancellationToken ct) =>
        _db.ExecuteWriteAsync((conn, tx, innerCt) =>
        {
            innerCt.ThrowIfCancellationRequested();
            var currentJson = PersonEditorDataRepository.ReadDisplayOverridesJson(conn, tx, personId);
            var revision = Revision(currentJson);
            if (revision != request.ExpectedRevision)
            {
                return new PersonEditorWriteResult(false, revision);
            }

            if (!LibraryTagCatalog.TryNormalize(request.LocalTags, out var tags, out _))
            {
                return new PersonEditorWriteResult(false, revision);
            }

            var normalizedOverrides = request.DisplayOverrides
                .Where(pair => !string.IsNullOrWhiteSpace(pair.Value))
                .ToDictionary(pair => pair.Key, pair => pair.Value.Trim(), StringComparer.OrdinalIgnoreCase);
            normalizedOverrides["custom_tags"] = string.Join("; ", tags);

            var nextJson = normalizedOverrides.Count == 0 ? null : JsonSerializer.Serialize(normalizedOverrides);
            var updated = PersonEditorDataRepository.UpdateDisplayOverrides(conn, tx, personId, nextJson, currentJson);
            if (updated == 0)
            {
                var latestJson = PersonEditorDataRepository.ReadDisplayOverridesJson(conn, tx, personId);
                return new PersonEditorWriteResult(false, Revision(latestJson));
            }

            PersonEditorDataRepository.InsertManualOverrideActivity(
                conn,
                tx,
                SystemActionType.MetadataManualOverride,
                personId,
                request.ProfileId,
                JsonSerializer.Serialize(new { display_overrides = normalizedOverrides.Keys, library_tags = tags.Count }),
                "Person details and local library fields updated");

            return new PersonEditorWriteResult(true, Revision(nextJson));
        }, ct);

    private static IReadOnlyDictionary<string, string> DeserializeStringMap(string? json)
    {
        if (string.IsNullOrWhiteSpace(json))
        {
            return new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        }

        try
        {
            return JsonSerializer.Deserialize<Dictionary<string, string>>(json)
                ?? new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        }
        catch (JsonException)
        {
            return new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        }
    }

    private static long Revision(string? json)
    {
        if (string.IsNullOrWhiteSpace(json))
        {
            return 0;
        }

        var digest = SHA256.HashData(Encoding.UTF8.GetBytes(json));
        return BinaryPrimitives.ReadInt64BigEndian(digest) & long.MaxValue;
    }

    private static string FormatHistoryLabel(string actionType) => actionType switch
    {
        SystemActionType.PersonHydrated => "Identity enriched",
        SystemActionType.CoverArtSaved => "Artwork updated",
        SystemActionType.MetadataManualOverride => "Person edited",
        _ => actionType,
    };

    private static string ClassifyHistory(string actionType) => actionType switch
    {
        SystemActionType.CoverArtSaved => "artwork",
        SystemActionType.PersonHydrated => "match",
        _ => "metadata",
    };

}

public sealed record PersonEditorWriteResult(bool Saved, long Revision);

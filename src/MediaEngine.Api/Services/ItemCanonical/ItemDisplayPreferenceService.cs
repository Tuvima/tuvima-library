using MediaEngine.Api.Services.EditSession;
using MediaEngine.Contracts.Items;
using MediaEngine.Domain.Constants;
using MediaEngine.Domain.Contracts;
using MediaEngine.Domain.Entities;
using MediaEngine.Domain.Enums;
using MediaEngine.Domain.Models;
using MediaEngine.Domain.Services;
using MediaEngine.Storage.Contracts;

namespace MediaEngine.Api.Services.ItemCanonical;

/// <summary>
/// Saves the presentation-only overrides of an item (its display values, shared by the library) and the editor preferences a profile
/// keeps for it, with the checks that keep a Series, a bad value and a stale revision out. Moved out of <c>ItemCanonicalEndpoints</c>
/// unchanged (health pass WP19 file 3).
/// </summary>
internal sealed class ItemDisplayPreferenceService(
    ISystemActivityRepository activityRepo,
    IItemCanonicalRepository itemCanonicalData,
    EditorSeriesGuard seriesGuard,
    IProfileWorkPreferencesRepository preferences)
{
    public async Task<ItemCanonicalOutcome<ItemDisplayOverridesResponse>> SaveDisplayOverridesAsync(
        Guid entityId,
        ItemDisplayOverridesRequest request,
        CancellationToken ct)
    {
        if (request.Fields.Count == 0)
        {
            return ItemCanonicalOutcome.BadRequest("At least one display override is required.");
        }

        var unsupportedKeys = request.Fields.Keys
            .Where(key => !DetailDisplayOverrideCatalog.IsAllowed(key.Trim()))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .OrderBy(key => key, StringComparer.OrdinalIgnoreCase)
            .ToList();
        if (unsupportedKeys.Count > 0)
        {
            return ItemCanonicalOutcome.BadRequest($"Unsupported display override field(s): {string.Join(", ", unsupportedKeys)}.");
        }

        foreach (var (key, value) in request.Fields)
        {
            if (!DetailDisplayOverrideCatalog.TryValidateValue(key, value, out _, out var validationError))
            {
                return ItemCanonicalOutcome.BadRequest(validationError ?? $"Invalid display override for '{key}'.");
            }
        }

        var displayOverrideState = await itemCanonicalData.LoadDisplayOverridesAsync(entityId, ct);
        if (!displayOverrideState.WorkExists)
        {
            return ItemCanonicalOutcome.NotFound($"No work found for {entityId}.");
        }

        // A Series is a grouping that comes from its members' matches and is never edited (universal editor v5 D7).
        if (await seriesGuard.IsSeriesAsync(entityId, ct))
        {
            return ItemCanonicalOutcome.BadRequest(MediaEngine.Api.Services.EditSession.EditSessionReasons.SeriesIsReadOnly);
        }

        var current = displayOverrideState.Values;
        var updatedKeys = DetailDisplayOverrideCatalog.ApplyChanges(current, request.Fields).ToList();

        if (updatedKeys.Count == 0)
        {
            return ItemCanonicalOutcome.BadRequest("No valid display override fields were provided.");
        }

        if (!await itemCanonicalData.SaveDisplayOverridesAsync(entityId, current, ct))
        {
            return ItemCanonicalOutcome.NotFound($"No work found for {entityId}.");
        }

        await activityRepo.LogAsync(new SystemActivityEntry
        {
            OccurredAt = DateTimeOffset.UtcNow,
            ActionType = SystemActionType.MetadataManualOverride,
            EntityId = entityId,
            EntityType = "Work",
            Detail = $"Saved display overrides for {updatedKeys.Count} field(s): {string.Join(", ", updatedKeys.Distinct(StringComparer.OrdinalIgnoreCase))}.",
        }, ct);

        return new ItemDisplayOverridesResponse
        {
            EntityId = entityId,
            FieldsUpdated = updatedKeys.Count,
            UpdatedKeys = updatedKeys.Distinct(StringComparer.OrdinalIgnoreCase).OrderBy(key => key, StringComparer.OrdinalIgnoreCase).ToList(),
            DisplayOverrides = current,
            Message = $"Saved {updatedKeys.Count} display override field(s).",
        };
    }

    public async Task<ItemEditorPreferencesResponse> GetEditorPreferencesAsync(Guid entityId, Guid profileId, CancellationToken ct)
    {
        var current = await preferences.GetAsync(profileId, entityId, ct);
        return ToEditorPreferencesResponse(current);
    }

    public async Task<ItemCanonicalOutcome<ItemEditorPreferencesResponse>> SaveEditorPreferencesAsync(
        Guid entityId,
        Guid profileId,
        ItemEditorPreferencesRequest request,
        CancellationToken ct)
    {
        var unsupportedKeys = request.DisplayOverrides.Keys
            .Where(key => !DetailDisplayOverrideCatalog.IsAllowed(key.Trim()))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .OrderBy(key => key, StringComparer.OrdinalIgnoreCase)
            .ToList();
        if (unsupportedKeys.Count > 0)
        {
            return ItemCanonicalOutcome.BadRequest($"Unsupported display override field(s): {string.Join(", ", unsupportedKeys)}.");
        }

        foreach (var (key, value) in request.DisplayOverrides)
        {
            if (!DetailDisplayOverrideCatalog.TryValidateValue(key, value, out _, out var validationError))
            {
                return ItemCanonicalOutcome.BadRequest(validationError ?? $"Invalid display override for '{key}'.");
            }
        }

        var localTags = request.LocalTags
            .Select(tag => tag.Trim())
            .Where(tag => tag.Length > 0)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();
        if (localTags.Count > 30 || localTags.Any(tag => tag.Length > 64))
        {
            return ItemCanonicalOutcome.BadRequest("Use at most 30 local tags, each no longer than 64 characters.");
        }

        if (request.DisplayOverrides.Keys.Any(key => string.Equals(key.Trim(), "custom_tags", StringComparison.OrdinalIgnoreCase)))
        {
            return ItemCanonicalOutcome.BadRequest("Custom tags are library-wide. Save them through the shared item display overrides.");
        }

        var currentPreferences = await preferences.GetAsync(profileId, entityId, ct);
        var baselineTags = currentPreferences.LocalTags
            .Select(tag => tag.Trim())
            .Where(tag => tag.Length > 0)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();
        if (!localTags.SequenceEqual(baselineTags, StringComparer.OrdinalIgnoreCase))
        {
            return ItemCanonicalOutcome.BadRequest("Profile-local tags are legacy data and cannot be changed here. Use library-wide custom tags instead.");
        }

        var result = await preferences.SaveAsync(new EditorPreferencesSaveCommand(
            profileId,
            entityId,
            request.ExpectedRevision,
            request.DisplayOverrides,
            localTags), ct);

        if (!result.WorkExists)
        {
            return ItemCanonicalOutcome.NotFound($"No work found for {entityId}.");
        }

        if (!result.ProfileExists)
        {
            return ItemCanonicalOutcome.NotFound($"No profile found for {profileId}.");
        }

        var response = ToEditorPreferencesResponse(result.Preferences, result.DisplayOverrides);
        if (result.Conflict)
        {
            // Not a bare ad-hoc error: this returns the same typed ItemEditorPreferencesResponse
            // body declared by .Produces<ItemEditorPreferencesResponse>(Status409Conflict) below,
            // so it deliberately does not route through ApiErrors (which only emits a string
            // "detail" problem+json body and would change this endpoint's documented 409 shape).
            return ItemCanonicalOutcome.ConflictWithAnswer(response);
        }

        await activityRepo.LogAsync(new SystemActivityEntry
        {
            OccurredAt = DateTimeOffset.UtcNow,
            ActionType = SystemActionType.MetadataManualOverride,
            EntityId = entityId,
            EntityType = "Work",
            Detail = "Saved local display and profile preferences from the inline editor.",
        }, ct);

        return response;
    }

    private static ItemEditorPreferencesResponse ToEditorPreferencesResponse(
        ProfileWorkPreferences preferences,
        IReadOnlyDictionary<string, string>? displayOverrides = null) => new()
        {
            ProfileId = preferences.ProfileId,
            WorkId = preferences.WorkId,
            LocalTags = preferences.LocalTags,
            Revision = preferences.Revision,
            UpdatedAt = preferences.UpdatedAt,
            DisplayOverrides = displayOverrides ?? new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase),
        };
}

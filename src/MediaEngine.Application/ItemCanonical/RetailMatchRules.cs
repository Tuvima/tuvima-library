using MediaEngine.Application.Canonical;
using MediaEngine.Application.ReadModels;
using MediaEngine.Contracts.Matching;
using MediaEngine.Domain;
using MediaEngine.Domain.Constants;
using MediaEngine.Domain.Contracts;
using MediaEngine.Domain.Entities;
using MediaEngine.Domain.Models;
using MediaEngine.Storage.Contracts;

namespace MediaEngine.Application.ItemCanonical;

/// <summary>
/// What the retail match preview and the retail match both read the same way: the fields and identifiers a request selects for its field
/// group, the identity revision the item was last saved with, and how a move of the item to another parent is shown. Moved out of
/// <c>ItemCanonicalEndpoints</c> unchanged (health pass WP19 file 3).
/// </summary>
internal static class RetailMatchRules
{
    internal static Dictionary<string, string> GetSelectedRetailFields(
        CanonicalTargetPolicy policy,
        IReadOnlyDictionary<string, string> requiredFields,
        IReadOnlyDictionary<string, string> suggestedFields)
    {
        var allowedKeys = policy.RequiredFieldKeys
            .Concat(policy.SuggestedFieldKeys)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
        return requiredFields
            .Concat(suggestedFields)
            .Where(pair => allowedKeys.Contains(pair.Key) && !string.IsNullOrWhiteSpace(pair.Value))
            .ToDictionary(pair => pair.Key, pair => pair.Value, StringComparer.OrdinalIgnoreCase);
    }

    internal static Dictionary<string, string> GetSelectedRetailBridgeIds(
        CanonicalTargetPolicy policy,
        IReadOnlyDictionary<string, string> bridgeIds) =>
        bridgeIds
            .Where(pair => policy.BridgeIdKeys.Contains(pair.Key, StringComparer.OrdinalIgnoreCase)
                           && !string.IsNullOrWhiteSpace(pair.Value))
            .ToDictionary(pair => pair.Key, pair => pair.Value, StringComparer.OrdinalIgnoreCase);

    internal static async Task<string> GetIdentityRevisionAsync(
        ICanonicalValueRepository canonicalRepo,
        Guid identityTarget,
        CancellationToken ct) =>
        (await canonicalRepo.GetByEntityAsync(identityTarget, ct))
            .Where(value => string.Equals(value.Key, MetadataFieldConstants.IdentityRevision, StringComparison.OrdinalIgnoreCase))
            .OrderByDescending(value => value.LastScoredAt)
            .Select(value => value.Value)
            .FirstOrDefault() ?? "<none>";

    internal static bool HasStaleExpectedRevision(string? expectedRevision, string currentRevision) =>
        !string.IsNullOrWhiteSpace(expectedRevision)
        && !string.Equals(expectedRevision, currentRevision, StringComparison.Ordinal);

    internal static bool RequiresExpectedRevision(MembershipPreviewEnvelope preview) =>
        string.Equals(preview.Action, "move_child", StringComparison.OrdinalIgnoreCase)
        && preview.CanApply;

    internal static RetailMatchMovePreviewDto ToRetailMatchMovePreview(
        Guid entityId,
        Guid identityTargetId,
        string currentRevision,
        string? expectedRevision,
        WorkLineage lineage,
        MembershipPreviewEnvelope hierarchy) => new()
        {
            EntityId = entityId,
            IdentityTargetId = identityTargetId,
            CurrentIdentityRevision = currentRevision,
            ExpectedIdentityRevision = expectedRevision,
            Action = hierarchy.Action,
            RequiresParentMoveConfirmation = RequiresExpectedRevision(hierarchy),
            CanApply = hierarchy.CanApply,
            CurrentParentEntityId = lineage.ParentWorkId,
            TargetParentEntityId = hierarchy.TargetParentEntityId,
            TargetRootEntityId = hierarchy.TargetRootEntityId,
            CurrentPath = hierarchy.CurrentPath,
            TargetPath = hierarchy.TargetPath,
            SourceParentWillBeEmpty = hierarchy.SourceParentWillBeEmpty,
            Message = hierarchy.Message,
            ConflictMessage = hierarchy.ConflictMessage,
        };
}

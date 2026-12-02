using MediaEngine.Contracts.Matching;
using MediaEngine.Domain;
using MediaEngine.Domain.Constants;
using MediaEngine.Domain.Contracts;
using MediaEngine.Domain.Entities;
using MediaEngine.Domain.Enums;
using MediaEngine.Domain.Models;
using MediaEngine.Domain.Services;

namespace MediaEngine.Api.Services.Canonical;

/// <summary>
/// What a field group of an item may carry when it is matched: the fields it needs, the identifiers a provider gives for it and where it
/// is searched. Moved out of <c>ItemCanonicalEndpoints</c> unchanged (health pass WP19 file 3).
/// </summary>
internal sealed record CanonicalTargetPolicy(
    string MediaType,
    string TargetKind,
    string TargetFieldGroup,
    IReadOnlyList<string> RequiredFieldKeys,
    IReadOnlyList<string> SuggestedFieldKeys,
    IReadOnlyList<string> BridgeIdKeys,
    IReadOnlyList<string> QidFieldKeys,
    IReadOnlyList<string> QueryFieldKeys,
    bool SearchRetail,
    bool SearchUniverse,
    bool AllowsTextOnly);

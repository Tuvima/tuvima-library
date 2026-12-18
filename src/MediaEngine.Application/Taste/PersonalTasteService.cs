using System.Globalization;
using MediaEngine.AI.Infrastructure;
using MediaEngine.Application.Taste;
using MediaEngine.Contracts.Taste;
using MediaEngine.Domain.Activity;
using MediaEngine.Domain.Authorization;
using MediaEngine.Domain.Contracts;
using MediaEngine.Domain.Models;

namespace MediaEngine.Application.Taste;

public enum PersonalTasteFailure
{
    None,
    BadRequest,
    Forbidden,
    NotFound,
}

/// <summary>A successful answer, or the reason it was refused and the sentence to show.</summary>
public sealed record PersonalTasteResult<T>(T? Value, PersonalTasteFailure Failure, string? Message)
{
    public bool IsSuccess => Failure == PersonalTasteFailure.None;

    public static PersonalTasteResult<T> Ok(T value) => new(value, PersonalTasteFailure.None, null);

    public static PersonalTasteResult<T> Fail(PersonalTasteFailure failure, string message) => new(default, failure, message);
}

/// <summary>
/// The Taste page's reads and edits. The Engine decides whose taste the caller may see through
/// <see cref="IPersonalScopeAuthorizer"/> (which also records the viewing of other people's taste); only the signed-in
/// person may change their own taste, and nobody changes anyone else's. The learned profile is never rewritten: removals
/// and additions are stored separately and applied here on read.
/// </summary>
public sealed class PersonalTasteService(
    IPersonalScopeAuthorizer scopes,
    ITasteProfiler profiler,
    ITasteOverrideRepository overrides,
    IProfileRepository profiles,
    IPersonalActivityRepository activity,
    IVibeVocabularySource vibeVocabulary,
    TimeProvider clock, ITasteWording connected)
{
    private const int GenreSuggestionLimit = 60;
    private const int ShiftMonths = 12;

    public async Task<PersonalTasteResult<TasteViewDto>> GetAsync(RequestAuthority authority, string? scope, CancellationToken ct)
    {
        var parsed = ParseScope(scope);
        if (parsed is null)
        {
            return PersonalTasteResult<TasteViewDto>.Fail(
                PersonalTasteFailure.BadRequest, "The scope is me, profile:{id}, household:{id} or everyone.");
        }

        var decision = await scopes.AuthorizeAsync(authority, PersonalScopeKind.Taste, parsed.Value.Scope, ct).ConfigureAwait(false);
        if (!decision.Allowed)
        {
            return Refused(decision);
        }

        var active = authority.ActiveProfileId;
        var people = (await profiles.GetAllAsync(ct).ConfigureAwait(false))
            .Where(profile => decision.AllProfiles || decision.ProfileIds.Contains(profile.Id))
            .OrderByDescending(profile => profile.Id == active)
            .ThenBy(profile => profile.DisplayName, StringComparer.CurrentCultureIgnoreCase)
            .ToList();
        var changes = await overrides.ListAsync(
            decision.AllProfiles ? null : decision.ProfileIds, ct).ConfigureAwait(false);

        var view = new TasteViewDto { Scope = parsed.Value.Text, IncludesOthers = decision.IncludesOthers };
        foreach (var profile in people)
        {
            var learned = await profiler.GetProfileAsync(profile.Id, ct).ConfigureAwait(false);
            var taste = learned.Status == TasteProfileBuildStatus.Generated ? learned.Profile : null;
            var own = changes.Where(change => change.ProfileId == profile.Id).ToList();
            var summary = await activity.GetSummaryAsync(profile.Id, ct).ConfigureAwait(false);
            var ratings = await overrides.GetRatingCountsAsync(profile.Id, ct).ConfigureAwait(false);
            var shifts = await activity.GetFinishedByMonthAsync(profile.Id, ShiftsSince(), ct).ConfigureAwait(false);
            view.People.Add(new TastePersonDto
            {
                ProfileId = profile.Id.ToString("D"),
                Person = decision.IncludesOthers ? profile.DisplayName : null,
                IsYou = profile.Id == active,
                Genres = TasteOverrides.Items(taste?.GenreDistribution, own, TasteGroups.Genre),
                Moods = TasteOverrides.Items(taste?.MoodPreferences, own, TasteGroups.Mood),
                Eras = TasteOverrides.Items(taste?.EraPreferences, own, TasteGroups.Era),
                MediaMix = taste is null ? [] : new Dictionary<string, double>(taste.MediaTypeMix),
                Summary = taste?.Summary,
                LastUpdatedAt = taste?.LastUpdatedAt.UtcDateTime.ToString("O", CultureInfo.InvariantCulture),
                FinishedTitleCount = summary.FinishedCount,
                LikeCount = ratings.Likes,
                DislikeCount = ratings.Dislikes,
                Shifts = MonthsOf(shifts),
            });
        }

        if (!decision.IncludesOthers && authority.PrincipalKind == PrincipalKind.Human && active is { } self
            && scopes.CanEditTaste(authority, self) && view.People.SingleOrDefault(p => p.IsYou) is { } ownPerson)
        {
            await connected.TasteAsync(ownPerson, null, ct);
        }

        view.Suggestions = await SuggestionsAsync(ct).ConfigureAwait(false);
        return PersonalTasteResult<TasteViewDto>.Ok(view);
    }

    // The start of the first month of the shifts window, so the oldest month is whole.
    private DateTimeOffset ShiftsSince()
    {
        var now = clock.GetUtcNow();
        return new DateTimeOffset(now.Year, now.Month, 1, 0, 0, 0, TimeSpan.Zero).AddMonths(-(ShiftMonths - 1));
    }

    private static List<TasteMonthDto> MonthsOf(IReadOnlyList<PersonalFinishedMonthGenre> rows) =>
    [
        .. rows
            .GroupBy(row => row.Month, StringComparer.Ordinal)
            .OrderBy(group => group.Key, StringComparer.Ordinal)
            .Select(group => new TasteMonthDto
            {
                Month = group.Key,
                Finished = group.Sum(row => row.Titles),
                Genres = group
                    .SelectMany(row => MediaEngine.Domain.Text.GenreLabels.Split(row.Genre).Select(label => (Label: label, row.Titles)))
                    .GroupBy(entry => entry.Label, StringComparer.Ordinal)
                    .ToDictionary(genre => genre.Key, genre => genre.Sum(entry => entry.Titles), StringComparer.Ordinal),
            }),
    ];

    public async Task<bool> GenerateAsync(RequestAuthority authority, GenerateTasteRequest request, CancellationToken ct)
    {
        if (authority.PrincipalKind != PrincipalKind.Human || authority.ActiveProfileId is not { } id
            || !scopes.CanEditTaste(authority, id) || string.IsNullOrEmpty(request.Approval))
        {
            return false;
        }

        var view = await GetAsync(authority, "me", ct);
        return view.Value?.People.SingleOrDefault(p => p.IsYou) is { } person && person.SummaryApproval == request.Approval
            && await connected.TasteAsync(person, request.Approval, ct);
    }

    public Task<PersonalTasteResult<bool>> AddAsync(RequestAuthority authority, string? group, string? value, CancellationToken ct) =>
        ChangeAsync(authority, group, value, TasteOverrideActions.Added, ct);

    public Task<PersonalTasteResult<bool>> RemoveAsync(RequestAuthority authority, string? group, string? value, CancellationToken ct) =>
        ChangeAsync(authority, group, value, TasteOverrideActions.Removed, ct);

    private async Task<PersonalTasteResult<bool>> ChangeAsync(
        RequestAuthority authority, string? group, string? value, string action, CancellationToken ct)
    {
        // Only a signed-in person edits, and only their own taste. A paired app acts for a person but never edits their taste.
        if (authority.PrincipalKind != PrincipalKind.Human ||
            authority.ActiveProfileId is not { } profileId ||
            !scopes.CanEditTaste(authority, profileId))
        {
            return PersonalTasteResult<bool>.Fail(PersonalTasteFailure.Forbidden, "You can only change your own taste.");
        }

        if (TasteOverrides.ToStoredGroup(group) is not { } stored)
        {
            return PersonalTasteResult<bool>.Fail(PersonalTasteFailure.BadRequest, "A group is genres, moods or eras.");
        }

        if (TasteOverrides.Normalize(stored, value) is not { } normalized)
        {
            return PersonalTasteResult<bool>.Fail(
                PersonalTasteFailure.BadRequest,
                stored == TasteGroups.Era
                    ? "An era is a decade such as 1990s."
                    : $"A value is 1 to {TasteOverrides.MaxValueLength} characters.");
        }

        await overrides.SetAsync(profileId, stored, normalized, action, clock.GetUtcNow(), ct).ConfigureAwait(false);
        return PersonalTasteResult<bool>.Ok(true);
    }

    private async Task<TasteSuggestionsDto> SuggestionsAsync(CancellationToken ct)
    {
        var vocabulary = vibeVocabulary.Current;
        var moods = vocabulary.Books
            .Concat(vocabulary.MoviesTv).Concat(vocabulary.Music).Concat(vocabulary.Comics)
            .Select(mood => mood.Trim().ToLowerInvariant())
            .Where(mood => mood.Length > 0)
            .Distinct()
            .Order(StringComparer.Ordinal)
            .ToList();
        return new TasteSuggestionsDto
        {
            Genres = [.. (await overrides.ListKnownGenresAsync(GenreSuggestionLimit, ct).ConfigureAwait(false))
                .SelectMany(MediaEngine.Domain.Text.GenreLabels.Split)
                .Distinct(StringComparer.Ordinal)
                .Take(GenreSuggestionLimit)],
            Moods = moods,
            Eras = TasteOverrides.DecadeSuggestions(clock.GetUtcNow().Year),
        };
    }

    private static PersonalTasteResult<TasteViewDto> Refused(PersonalScopeDecision decision) => decision.Refusal switch
    {
        PersonalScopeRefusal.UnknownTarget => PersonalTasteResult<TasteViewDto>.Fail(
            PersonalTasteFailure.NotFound, "That person or household was not found."),
        PersonalScopeRefusal.UnlockRequired => PersonalTasteResult<TasteViewDto>.Fail(
            PersonalTasteFailure.Forbidden, "Unlock administrator access to see other people's taste."),
        PersonalScopeRefusal.NotSignedIn => PersonalTasteResult<TasteViewDto>.Fail(
            PersonalTasteFailure.Forbidden, "Sign in as a person to see taste."),
        _ => PersonalTasteResult<TasteViewDto>.Fail(PersonalTasteFailure.Forbidden, "You can't see that taste."),
    };

    private static (PersonalScope Scope, string Text)? ParseScope(string? text)
    {
        var value = text?.Trim() ?? string.Empty;
        if (value.Length == 0 || value.Equals("me", StringComparison.OrdinalIgnoreCase))
        {
            return (PersonalScope.Self, "me");
        }

        if (value.Equals("everyone", StringComparison.OrdinalIgnoreCase))
        {
            return (PersonalScope.Everyone, "everyone");
        }

        var split = value.IndexOf(':', StringComparison.Ordinal);
        if (split > 0 && Guid.TryParse(value[(split + 1)..], out var id) && id != Guid.Empty)
        {
            switch (value[..split].ToLowerInvariant())
            {
                case "profile":
                    return (PersonalScope.Profile(id), $"profile:{id:D}");
                case "household":
                    return (PersonalScope.Household(id), $"household:{id:D}");
            }
        }

        return null;
    }
}

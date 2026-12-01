using System.Collections.Concurrent;
using MediaEngine.Contracts.LocalAssets;
using MediaEngine.Contracts.Paging;
using MediaEngine.Domain.Authorization;
using MediaEngine.Domain.Contracts;
using MediaEngine.Domain.PersonalMedia;
using MediaEngine.Storage.Contracts;
using MediaEngine.Storage.View;

namespace MediaEngine.Api.Services.View;

public sealed class ViewOtherPeopleService(
    IDatabaseConnection database,
    IAuthorizationAuditWriter audit,
    TimeProvider clock) : IViewOtherPeopleAuditor, IViewOtherPeopleService
{
    public const string OpenedEventType = "view.other_household_opened";
    public const string PersonalSubject = "view_personal_space";
    public const string SharedSubject = "view_shared_library";

    /// <summary>A viewer who keeps looking at the same space is recorded once per hour, not once per photo.</summary>
    public static readonly TimeSpan RecordWindow = TimeSpan.FromHours(1);

    private readonly ConcurrentDictionary<(Guid Actor, string Subject, string Id), DateTimeOffset> _recent = new();
    private readonly SemaphoreSlim _gate = new(1, 1);

    public async Task RecordOpenAsync(RequestAuthority actor, ResolvedViewScope scope, CancellationToken ct = default)
    {
        if (actor.AccountId is not { } accountId || scope.OtherHouseholdId is not { } household)
        {
            throw new InvalidOperationException("Only a signed-in person opens another household's photos.");
        }

        var shared = scope.Kind == ViewScopeKind.Shared;
        var subjectType = shared ? SharedSubject : PersonalSubject;
        var subjectId = (shared ? household : scope.ProfileId ?? throw new InvalidOperationException("Missing person."))
            .ToString("D");
        var key = (accountId, subjectType, subjectId);
        var now = clock.GetUtcNow();
        if (_recent.TryGetValue(key, out var last) && now - last < RecordWindow)
        {
            return;
        }

        // Many thumbnails load at once; only the first of them writes.
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            if (_recent.TryGetValue(key, out last) && now - last < RecordWindow)
            {
                return;
            }

            using var connection = database.CreateConnection();
            var latest = ViewOtherPeopleReadRepository.QueryLatestOpening(connection, OpenedEventType, accountId, subjectType, subjectId, ct);
            var lastRecorded = latest is null
                ? (DateTimeOffset?)null
                : DateTimeOffset.Parse(latest, System.Globalization.CultureInfo.InvariantCulture);
            if (lastRecorded is { } recorded && now - recorded < RecordWindow)
            {
                // Remember the real time of the last row, so a look after that hour is still recorded.
                _recent[key] = recorded;
                return;
            }

            await audit.WriteAsync(new AuthorizationAuditEvent(
                OpenedEventType,
                now,
                accountId,
                actor.ActiveProfileId,
                null,
                subjectType,
                subjectId,
                new Dictionary<string, string?>
                {
                    ["household_id"] = household.ToString("D"),
                    ["space"] = shared ? "shared" : "personal",
                }), ct).ConfigureAwait(false);
            _recent[key] = now;
        }
        finally
        {
            _gate.Release();
        }
    }

    public Task<ViewOtherPeopleDto> ListAsync(RequestAuthority caller, CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        using var connection = database.CreateConnection();
        var own = caller.ActiveProfileId is { } active
            ? ViewOtherPeopleReadRepository.QueryHouseholdOfProfile(connection, active, ct)
            : null;
        var rows = ViewOtherPeopleReadRepository.QueryOtherPeople(connection, own, ct);
        var households = rows
            .GroupBy(row => (row.HouseholdId, row.HouseholdName))
            .Select(group => new ViewOtherHouseholdDto(group.Key.HouseholdId, group.Key.HouseholdName,
                group.Select(row => new ViewOtherPersonDto(row.ProfileId, row.DisplayName, row.AvatarColor,
                    row.HasPersonalSpace)).ToList()))
            .ToList();
        return Task.FromResult(new ViewOtherPeopleDto(households));
    }

    public Task<ViewPhotoViewsPageDto> ListViewsAsync(RequestAuthority caller, PagedRequest page, CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        if (caller.PrincipalKind != PrincipalKind.Human || caller.ActiveProfileId is not { } activeProfile)
        {
            throw new UnauthorizedAccessException();
        }

        using var connection = database.CreateConnection();
        var household = ViewOtherPeopleReadRepository.QueryHouseholdOfProfile(connection, activeProfile, ct);
        // Personal-space views are only ever shown to the person whose photos were opened. The household's Shared
        // Library belongs to the household, so its views are also shown to the household's own administrator
        // (a household administrator of another household has a different ActiveProfileHouseholdId, and a server
        // administrator is not one unless they also look after that household).
        var includesSharedLibrary = caller.IsEffectiveHouseholdAdministrator
            && household is not null && caller.ActiveProfileHouseholdId == household;
        // json_extract compares the household stored on the row, so an event is only ever shown to its own household.
        var rows = ViewOtherPeopleReadRepository.QueryOpenings(
            connection, OpenedEventType, PersonalSubject, SharedSubject, household?.ToString("D"), includesSharedLibrary,
            activeProfile.ToString("D"), page.Limit + 1, page.Offset, ct);

        var items = new List<ViewPhotoViewDto>(rows.Count);
        foreach (var row in rows)
        {
            var shared = row.SubjectType == SharedSubject;
            items.Add(new ViewPhotoViewDto(row.Id,
                DateTimeOffset.Parse(row.ViewedAt, System.Globalization.CultureInfo.InvariantCulture),
                string.IsNullOrWhiteSpace(row.ViewerName) ? "A server administrator" : row.ViewerName,
                shared ? "Shared Library" : "Your photos", shared ? "shared" : "personal"));
        }

        return Task.FromResult(new ViewPhotoViewsPageDto(
            PagedResponse<ViewPhotoViewDto>.FromPage(items, page), includesSharedLibrary));
    }
}

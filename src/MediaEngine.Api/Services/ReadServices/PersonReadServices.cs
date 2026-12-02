using MediaEngine.Api.Models;
using MediaEngine.Api.Services.Artwork;
using MediaEngine.Api.Services.Display;
using MediaEngine.Application.Services;
using MediaEngine.Contracts.Persons;
using MediaEngine.Domain.Contracts;
using MediaEngine.Storage.Contracts;
using MediaEngine.Storage.ReadServices;

namespace MediaEngine.Api.Services.ReadServices;

public sealed class PersonAliasReadService : IPersonAliasReadService
{
    private readonly IPersonRepository _personRepo;
    private readonly IDatabaseConnection _db;

    public PersonAliasReadService(IPersonRepository personRepo, IDatabaseConnection db)
    {
        _personRepo = personRepo;
        _db = db;
    }

    public async Task<PersonAliasResponse?> GetAliasesAsync(Guid personId, ViewerCatalogue viewer, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(viewer);
        var person = await _personRepo.FindByIdAsync(personId, ct);
        if (person is null)
        {
            return null;
        }

        var linkedIds = new PersonLinkReadRepository(_db).GetLinkedPersonIds(personId, person.IsPseudonym);

        // A linked person is shown only when the viewer could open them (see LinkedPersonVisibility).
        var visible = await LinkedPersonVisibility.VisibleAsync(_personRepo, linkedIds, viewer, ct);
        var aliases = new List<PersonAliasItemResponse>();
        var preferredHeadshots = await PersonPreferredHeadshots.LoadAsync(_db, linkedIds.Where(visible.Contains));
        foreach (var aliasId in linkedIds.Where(visible.Contains))
        {
            var aliasPerson = await _personRepo.FindByIdAsync(aliasId, ct);
            if (aliasPerson is null)
            {
                continue;
            }

            aliases.Add(new PersonAliasItemResponse
            {
                Id = aliasPerson.Id,
                Name = aliasPerson.Name,
                Roles = aliasPerson.Roles,
                HeadshotUrl = preferredHeadshots.BuildUrl(aliasPerson.Id, aliasPerson.LocalHeadshotPath, aliasPerson.HeadshotUrl),
                IsPseudonym = aliasPerson.IsPseudonym,
                WikidataQid = aliasPerson.WikidataQid,
                Relationship = person.IsPseudonym ? "real_person" : "pen_name",
            });
        }

        return new PersonAliasResponse
        {
            PersonId = personId,
            PersonName = person.Name,
            IsPseudonym = person.IsPseudonym,
            Aliases = aliases,
        };
    }
}

public sealed class PersonPresenceReadService : IPersonPresenceReadService
{
    private readonly IPersonRepository _personRepo;

    public PersonPresenceReadService(IPersonRepository personRepo)
    {
        _personRepo = personRepo;
    }

    public async Task<IReadOnlyDictionary<string, Dictionary<string, int>>> GetPresenceAsync(
        IReadOnlyList<Guid> personIds,
        ViewerCatalogue viewer,
        CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(viewer);

        // Only the credits on files the viewer may see are counted, so a title in the Vault, in a hidden library or above the viewer's
        // content limit adds nothing. A person with no visible credit has no entry at all (Vault sections spec D27, D32).
        var credits = await _personRepo.GetPresenceCreditsAsync(personIds, ct);
        return credits
            .Where(credit => viewer.CanSeeCredit(credit.WorkId, credit.AssetId, credit.LibraryId))
            .GroupBy(credit => credit.PersonId)
            .ToDictionary(
                person => person.Key.ToString(),
                person => person
                    .GroupBy(credit => credit.MediaType, StringComparer.OrdinalIgnoreCase)
                    .ToDictionary(
                        type => type.First().MediaType,
                        type => type.Select(credit => credit.DisplayWorkId).Distinct().Count(),
                        StringComparer.OrdinalIgnoreCase));
    }
}

public sealed class PersonWorksReadService : IPersonWorksReadService
{
    private readonly IPersonRepository _personRepo;
    private readonly IDatabaseConnection _db;

    public PersonWorksReadService(IPersonRepository personRepo, IDatabaseConnection db)
    {
        _personRepo = personRepo;
        _db = db;
    }

    public async Task<IReadOnlySet<Guid>> GetCollectionIdsForPersonAsync(Guid personId, CancellationToken ct)
    {
        var person = await _personRepo.FindByIdAsync(personId, ct);
        if (person is null)
        {
            return new HashSet<Guid>();
        }

        return new PersonLinkReadRepository(_db).GetCollectionIdsForPerson(personId);
    }
}

public sealed class PersonAssetScopeReadService : IPersonAssetScopeReadService
{
    private const string CreditsKey = "person-credits:primary";

    private readonly IPersonRepository _personRepo;
    private readonly IDatabaseConnection _db;
    private readonly SharedListCache? _shared;
    private readonly PersonLinkReadRepository _reads;

    /// <param name="shared">
    /// When given, the library's primary credits are read once and shared (reloaded behind the reader when they get old), because the
    /// People section asks for them in four separate requests and each one scanned the credits view for about a second. Without it
    /// every call reads the view itself.
    /// </param>
    public PersonAssetScopeReadService(IPersonRepository personRepo, IDatabaseConnection db, SharedListCache? shared = null)
    {
        _personRepo = personRepo;
        _db = db;
        _shared = shared;
        _reads = new PersonLinkReadRepository(db);
    }

    // Every primary credit of the library, as (person, file, role). Filtering by the viewer's files happens in memory.
    private async Task<IReadOnlyList<PersonPrimaryCreditRow>> LoadCreditsAsync(CancellationToken ct)
    {
        Task<IReadOnlyList<PersonPrimaryCreditRow>> Load()
        {
            return Task.FromResult(_reads.GetPrimaryCredits());
        }

        return _shared is null ? await Load() : await _shared.GetAsync(CreditsKey, Load, ct);
    }

    public async Task<IReadOnlyList<PersonSummaryResponse>> GetByCollectionAsync(
        Guid collectionId, ViewerCatalogue viewer, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(viewer);
        var visiblePersonIds = await GetCanonicalPersonIdsForCollectionAsync(collectionId, viewer.PrimaryAssetIds, ct);
        var persons = await GetByAssetIdsAsync(_reads.GetAssetIdsOfCollection(collectionId), ct);
        return persons.Where(person => visiblePersonIds.Contains(person.Id)).ToList();
    }

    public async Task<IReadOnlyList<PersonSummaryResponse>> GetByWorkAsync(
        Guid workId, ViewerCatalogue viewer, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(viewer);
        var visiblePersonIds = await GetCanonicalPersonIdsAsync(viewer.PrimaryAssetIdsOf(workId), ct);
        var persons = await GetByAssetIdsAsync(_reads.GetAssetIdsOfWork(workId), ct);
        return persons.Where(person => visiblePersonIds.Contains(person.Id)).ToList();
    }

    public async Task<IReadOnlySet<Guid>> GetCanonicalPersonIdsAsync(ViewerCatalogue viewer, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(viewer);
        ct.ThrowIfCancellationRequested();
        var assets = NormalizeAssetIds(viewer.PrimaryAssetIds).ToHashSet();
        if (assets.Count == 0)
        {
            return new HashSet<Guid>();
        }

        var credits = await LoadCreditsAsync(ct);
        return credits.Where(credit => assets.Contains(credit.AssetId)).Select(credit => credit.PersonId).ToHashSet();
    }

    private Task<IReadOnlySet<Guid>> GetCanonicalPersonIdsAsync(
        IReadOnlyCollection<Guid> assetIds,
        CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        var ids = NormalizeAssetIds(assetIds);
        if (ids.Length == 0)
        {
            return Task.FromResult<IReadOnlySet<Guid>>(new HashSet<Guid>());
        }

        return Task.FromResult(_reads.GetCanonicalPersonIdsForAssets(ids));
    }

    private Task<IReadOnlySet<Guid>> GetCanonicalPersonIdsForCollectionAsync(
        Guid collectionId,
        IReadOnlyCollection<Guid> assetIds,
        CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        var ids = NormalizeAssetIds(assetIds);
        if (ids.Length == 0)
        {
            return Task.FromResult<IReadOnlySet<Guid>>(new HashSet<Guid>());
        }

        return Task.FromResult(_reads.GetCanonicalPersonIdsForCollection(collectionId, ids));
    }

    public async Task<IReadOnlyDictionary<string, int>> GetCanonicalRoleCountsAsync(ViewerCatalogue viewer, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(viewer);
        ct.ThrowIfCancellationRequested();
        var assets = NormalizeAssetIds(viewer.PrimaryAssetIds).ToHashSet();
        if (assets.Count == 0)
        {
            return new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        }

        var credits = await LoadCreditsAsync(ct);
        return credits
            .Where(credit => assets.Contains(credit.AssetId) && !string.Equals(credit.Role, "Composer", StringComparison.Ordinal))
            .GroupBy(credit => credit.Role)
            .ToDictionary(group => group.Key, group => group.Select(credit => credit.PersonId).Distinct().Count(), StringComparer.OrdinalIgnoreCase);
    }

    private static Guid[] NormalizeAssetIds(IEnumerable<Guid> assetIds) =>
        assetIds.Where(id => id != Guid.Empty).Distinct().ToArray();

    private async Task<IReadOnlyList<PersonSummaryResponse>> GetByAssetIdsAsync(
        List<Guid> assetIds,
        CancellationToken ct)
    {
        var linked = await _personRepo.GetByMediaAssetsAsync(assetIds, ct);
        return linked
            .GroupBy(p => p.Id)
            .Select(group => group.First())
            .Select(p => new PersonSummaryResponse
            {
                Id = p.Id,
                Name = p.Name,
                Roles = p.Roles,
                WikidataQid = p.WikidataQid,
                HeadshotUrl = ApiImageUrls.BuildPersonHeadshotUrl(p.Id, p.LocalHeadshotPath, p.HeadshotUrl),
                HasLocalHeadshot = !string.IsNullOrEmpty(p.LocalHeadshotPath) && File.Exists(p.LocalHeadshotPath),
                Biography = p.Biography,
                Occupation = p.Occupation,
            })
            .ToList();
    }
}

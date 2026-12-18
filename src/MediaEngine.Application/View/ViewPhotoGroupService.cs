using System.Numerics;
using MediaEngine.Contracts.LocalAssets;
using MediaEngine.Domain.Contracts;
using MediaEngine.Domain.PersonalMedia;
using MediaEngine.Domain.Services;
using MediaEngine.Storage.Contracts;
using SkiaSharp;

namespace MediaEngine.Application.View;

internal sealed class ViewPhotoGroupService(
    IViewRequestProfileContext identity,
    IViewProfileRepository preferences,
    IViewResourceAuthorizationService authorization,
    IViewPhotoGroupRepository repository,
    AssetPathService paths)
{
    public async Task<ViewOutcome<IReadOnlyList<ViewPhotoGroupDto>>> ReadAsync(bool duplicates, Guid? stackId, CancellationToken ct)
    {
        var caller = await identity.ResolveAuthorityAsync(ct);
        if (!caller.IsAuthenticated || caller.ActiveProfileId is not { } owner)
        {
            return ViewOutcome.Unauthenticated();
        }
        var decision = await authorization.AuthorizeAsync(caller,
            new ViewResourceRequest(ViewScopeRequest.Mine, ViewResourceKind.Search, null), ct);
        if (!decision.IsAllowed || decision.Scope is not { Kind: ViewScopeKind.Mine } scope || scope.ProfileId != owner
            || scope.LibraryIds.Count != 1 || !(await preferences.GetPolicyAsync(owner, ct)).PhotosEnabled)
        {
            return ViewOutcome.Forbid();
        }

        var members = repository.Read(owner, scope.LibraryIds.Single(), duplicates, stackId, ct);
        var allowed = await authorization.AuthorizeManyAsync(caller, ViewResourceKind.Asset, members.Select(p => p.Id).ToArray(), ct);
        if (allowed.Outcome != ViewAccessOutcome.Allowed)
        {
            return ViewOutcome.Denied(allowed.Outcome);
        }

        var rows = members.Where(p => allowed.AllowedIds.Contains(p.Id)).DistinctBy(p => p.Id).ToList();
        var result = new List<ViewPhotoGroupDto>();
        if (!duplicates)
        {
            foreach (var stack in rows.GroupBy(p => p.StackId))
            {
                result.Add(new ViewPhotoGroupDto(stack.Key, false, stack.Select(Member).ToArray()));
            }
            return result;
        }

        var paired = new HashSet<Guid>();
        foreach (var group in rows.GroupBy(p => p.FileId))
        {
            PhotoGroupMember? prior = null;
            foreach (var row in group)
            {
                if (prior is null || Dismissed(prior, row))
                {
                    prior = row;
                    continue;
                }
                result.Add(new ViewPhotoGroupDto(null, true, [Member(prior), Member(row)]));
                paired.Add(prior.Id);
                paired.Add(row.Id);
                prior = null;
            }
        }

        // A visual match is a suggestion only. Bound decode work, use existing small View thumbnails
        // and skip images with too little detail to distinguish them. Never open originals here.
        var seen = new List<(PhotoGroupMember Row, ulong Hash)>();
        foreach (var row in rows.Where(p => !paired.Contains(p.Id)).Take(128))
        {
            ct.ThrowIfCancellationRequested();
            var file = paths.GetCentralDerivedPath("local-item", row.Id, "thumbnail", "thumbnail-640.jpg");
            if (Fingerprint(file) is not { } hash)
            {
                continue;
            }
            var match = seen.FindIndex(p => !Dismissed(p.Row, row) && p.Row.FileId != row.FileId
                && BitOperations.PopCount(p.Hash ^ hash) <= 5);
            if (match < 0)
            {
                seen.Add((row, hash));
                continue;
            }
            result.Add(new ViewPhotoGroupDto(null, false, [Member(seen[match].Row), Member(row)]));
            seen.RemoveAt(match);
        }
        return result;
    }

    private static ViewPhotoGroupMemberDto Member(PhotoGroupMember row) => new(row.Id, row.LibraryId, row.FileName, row.ByteSize);

    private static bool Dismissed(PhotoGroupMember a, PhotoGroupMember b) => a.KeepWith == b.Id || b.KeepWith == a.Id;

    internal static ulong? Fingerprint(string path)
    {
        try
        {
            if (!File.Exists(path))
            {
                return null;
            }
            using var codec = SKCodec.Create(path);
            if (codec is null || codec.Info.Width > 640 || codec.Info.Height > 640)
            {
                return null;
            }
            using var image = SKBitmap.Decode(codec);
            using var small = image?.Resize(new SKImageInfo(9, 8), new SKSamplingOptions(SKFilterMode.Linear));
            if (small is null)
            {
                return null;
            }
            static int Luma(SKColor pixel) => 3 * pixel.Red + 6 * pixel.Green + pixel.Blue;
            ulong bits = 0;
            var edges = 0;
            for (var y = 0; y < 8; y++)
            {
                for (var x = 0; x < 8; x++)
                {
                    var gap = Luma(small.GetPixel(x, y)) - Luma(small.GetPixel(x + 1, y));
                    bits = (bits << 1) | (gap > 0 ? 1UL : 0UL);
                    if (Math.Abs(gap) > 100)
                    {
                        edges++;
                    }
                }
            }
            return edges >= 12 && BitOperations.PopCount(bits) is >= 12 and <= 52 ? bits : null;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException)
        {
            return null;
        }
    }

    public async Task<ViewOutcome<ViewDone>> ChangeAsync(ViewPhotoGroupChange change, CancellationToken ct)
    {
        if (change.Items is not { Count: > 0 and <= 100 } || change.Items.Distinct().Count() != change.Items.Count)
        {
            return ViewOutcome.BadRequest("Choose up to 100 distinct photos.");
        }
        var caller = await identity.ResolveAuthorityAsync(ct);
        if (!caller.IsAuthenticated || caller.ActiveProfileId is not { } owner)
        {
            return ViewOutcome.Unauthenticated();
        }
        if (!(await preferences.GetPolicyAsync(owner, ct)).PhotosEnabled)
        {
            return ViewOutcome.Forbid();
        }

        Guid? libraryId = null;
        foreach (var id in change.Items)
        {
            var decision = await authorization.AuthorizeAsync(caller, new ViewResourceRequest(
                ViewScopeRequest.Mine, ViewResourceKind.Asset, id, ViewResourceAction.Manage), ct);
            if (!decision.IsAllowed || decision.Scope is not { Kind: ViewScopeKind.Mine } scope
                || scope.ProfileId != owner || scope.LibraryIds.Count != 1)
            {
                return ViewOutcome.Missing();
            }
            libraryId ??= scope.LibraryIds.Single();
            if (!scope.ContainsLibrary(libraryId.Value))
            {
                return ViewOutcome.Missing();
            }
        }

        return await repository.ChangeAsync(owner, libraryId!.Value, change.Action, change.Items.ToArray(), change.StackId, ct)
            ? ViewOutcome.NoContent() : ViewOutcome.Conflict("The group changed. Refresh your photos and try again.");
    }
}

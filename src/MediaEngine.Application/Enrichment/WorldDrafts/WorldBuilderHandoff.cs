namespace MediaEngine.Application.Enrichment.WorldDrafts;

// These objects stay on the server. Only the source owner can supply the selected
// stream, and only a separately cleared publisher can supply the reviewed graph.
// A rights revision is a new object. Never keep an HTTP request or its services here.
internal sealed record WorldPassageRights(WorldSelection Selection, long Revision, Guid Destination,
    bool Aligned, string? Track = null, long? PositionMs = null);

internal sealed record WorldGuideRights(StoryAccount Account, Guid Edition, Guid Asset, Guid Subject,
    WorldPlayback Playback, long Revision, long Access, Guid Destination, DateTimeOffset Until);

internal sealed partial class WorldRuntimeHost
{
    internal bool BindPassage(WorldRoutePermit permit, WorldPassageRights rights,
        Func<WorldPassageRights?> current, Func<CancellationToken, Task<Stream>> open, CancellationToken withdrawn)
    {
        var grant = rights.Selection.Grant;
        if (permit.Trial?.Matches(grant.Account.Work, grant.Edition, grant.Asset, grant.Hash) != true ||
            !rights.Aligned || rights.Destination != permit.Service || !withdrawn.CanBeCanceled ||
            !grant.Local || !grant.External || !grant.Public || !grant.Display || !grant.Retain || grant.Locked)
        {
            return false;
        }

        bool Valid() => !withdrawn.IsCancellationRequested && ReferenceEquals(rights, current());
        return SelectPassage(permit, rights.Selection, rights.Revision, open, Valid, rights.Track, rights.PositionMs);
    }

    internal bool PublishGuide(WorldRoutePermit permit, WorldGuideRights rights,
        Func<WorldGuideRights?> current, Func<WorldReading?> project, Func<int, long?> chapter,
        CancellationToken withdrawn)
    {
        if (permit.Trial?.Matches(rights.Account.Work, rights.Edition, rights.Asset, rights.Playback.AssetHash) != true ||
            rights.Destination != permit.Service || !withdrawn.CanBeCanceled ||
            rights.Account.Owner != permit.Profile || rights.Account.Library != permit.Library ||
            !rights.Account.Valid || rights.Edition == Guid.Empty || rights.Asset == Guid.Empty ||
            rights.Revision <= 0 || rights.Access <= 0)
        {
            return false;
        }

        bool Valid() => !withdrawn.IsCancellationRequested && rights.Until > Clock.GetUtcNow() &&
            ReferenceEquals(rights, current());
        WorldReading? Read()
        {
            if (!Valid() || project() is not { } reading || reading.Account != rights.Account ||
                reading.Edition != rights.Edition || reading.Asset != rights.Asset || reading.Playback != rights.Playback ||
                reading.Session.Revision != rights.Revision || reading.Session.Access != rights.Access ||
                reading.Session.Session == Guid.Empty || reading.Shareable.Count == 0 || !Valid())
            {
                return null;
            }
            return reading;
        }
        return Attach(permit, rights.Playback.Device, rights.Account.Work, rights.Subject, Read, chapter);
    }
}

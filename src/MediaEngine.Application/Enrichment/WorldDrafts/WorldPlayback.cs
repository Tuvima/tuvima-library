using MediaEngine.Contracts.Playback;

namespace MediaEngine.Application.Enrichment.WorldDrafts;

internal enum WorldSpoilers { Strict, Balanced, Unrestricted }

// A related work retains its own identity graph, edition, progress, citations and permissions.
// Its facts must never be applied to the current adaptation.
internal sealed record WorldEncounter(WorldReading Reading, Guid Subject, bool Confirmed);

internal sealed record WorldPlayback(Guid View, string Device, string? Following, string AssetHash,
    long Alignment, WorldSpoilers Mode, bool AllowDetail);

internal sealed record WorldPlacement(Guid Asset, string Hash, long Alignment, string Track, long Offset,
    long Access, Assertion Claim)
{
    internal bool Applies(WorldReading reading) => reading.Asset == Asset && reading.Session.Track == Track &&
        reading.Playback?.AssetHash == Hash && reading.Playback.Alignment == Alignment &&
        reading.Session.Offset == Offset && reading.Session.Access == Access;
}

internal static class WorldPlaybackPolicy
{
    internal static WorldSpoilers Resolve(bool child, bool previouslyProtected, WorldSpoilers? choice, bool authorized)
    {
        if (choice == null)
        {
            return child || previouslyProtected ? WorldSpoilers.Strict : WorldSpoilers.Balanced;
        }

        return authorized && Enum.IsDefined(choice.Value) ? choice.Value : WorldSpoilers.Strict;
    }

    // Confirmed progress comes from the server. Never advance a position based on wall time.
    internal static WorldReading? Bind(WorldReading reading, CompanionSessionDto selected, WorldPlayback binding,
        DateTimeOffset now, Func<int, long?> chapterPosition)
    {
        if (!reading.Authorized || selected.ProfileId != reading.Account.Owner || binding.View == Guid.Empty ||
            string.IsNullOrWhiteSpace(binding.Device) || binding.Device != selected.CompanionDeviceId ||
            string.IsNullOrWhiteSpace(binding.AssetHash) || binding.Alignment <= 0 || !Enum.IsDefined(binding.Mode) ||
            selected.ObservedAt > now || now - selected.ObservedAt > TimeSpan.FromSeconds(15))
        {
            return null;
        }

        static long? Milliseconds(double? seconds) => seconds is >= 0 and <= 31536000
            ? (long)Math.Floor(seconds.Value * 1000) : null;
        long? position;
        if (selected.Mode == CompanionModes.Follow && selected.IsFollowedDeviceLive && selected.Followed is { } device &&
            !string.IsNullOrWhiteSpace(binding.Following) && binding.Following == selected.FollowedDeviceId &&
            device.DeviceId == binding.Following && device.WorkId == reading.Account.Work && device.AssetId == reading.Asset &&
            device.PlaybackState is PlayerPlaybackStates.Playing or PlayerPlaybackStates.Paused &&
            device.UpdatedAt <= now && now - device.UpdatedAt <= TimeSpan.FromSeconds(30) &&
            (device.DurationSeconds == null || device.PositionSeconds <= device.DurationSeconds))
        {
            position = Milliseconds(device.PositionSeconds);
        }
        else if (selected.Mode == CompanionModes.Manual && binding.Following == null &&
            selected.Manual is { } manual && manual.WorkId == reading.Account.Work &&
            manual.Item?.AssetId == reading.Asset && manual.Item.WorkId == reading.Account.Work)
        {
            position = manual.PositionSeconds != null ? Milliseconds(manual.PositionSeconds)
                : manual.ChapterIndex is >= 0 ? chapterPosition(manual.ChapterIndex.Value) : null;
        }
        else
        {
            return null;
        }
        return position is >= 0 ? reading with { Position = position.Value, Playback = binding } : null;
    }

    // Only confirmed, reviewed placements on this exact track become eligible cues.
    internal static WorldPlacement? Place(WorldReading reading, WorldCursor cursor, WorldPassage passage, Assertion claim)
    {
        var grant = passage.Excerpt;
        if (reading.Playback is not { } playback || !reading.Authorized || !cursor.Aligned || !cursor.CanRead ||
            cursor.Permission != reading.Session.Access || cursor.PositionMs < passage.EndMs || cursor.PositionMs == null ||
            cursor.Selection.Grant != (grant with
            {
                Text = cursor.Selection.Grant.Text,
                Format = cursor.Selection.Grant.Format
            }) ||
            !claim.Reviewed || claim.Account != reading.Account || claim.Edition != reading.Edition ||
            grant.Account != reading.Account || grant.Edition != reading.Edition || grant.Asset != reading.Asset ||
            playback.AssetHash != grant.Hash || cursor.File.Asset != reading.Asset || cursor.File.Hash != grant.Hash ||
            cursor.Track != reading.Session.Track || cursor.Selection.Track != cursor.Track ||
            string.IsNullOrWhiteSpace(cursor.Track) || cursor.Selection.OffsetMs != reading.Session.Offset ||
            passage.EndMs is not long end || passage.StartMs is not long start || start < 0 || end <= start ||
            claim.Sources.Length != 1 || claim.Sources[0].Source != grant.Source || claim.Sources[0].Revision != grant.Revision ||
            !grant.Display || !grant.Retain || !grant.Public || grant.Locked || !grant.Local ||
            claim.Sources[0].Expires > grant.Expires)
        {
            return null;
        }
        return new(reading.Asset, playback.AssetHash, playback.Alignment, reading.Session.Track,
            reading.Session.Offset, reading.Session.Access, claim with { Reveal = Math.Max(end, claim.Reveal ?? 0), SafeIntroduction = false });
    }
}

// A one-detail reveal has no route to provider input, search, backlinks or persisted preferences.
internal sealed class WorldDetailReveal
{
    private readonly WorldReading _start;
    private readonly Guid _subject;
    private readonly WorldAnswer _answer;
    private bool _closed;

    private WorldDetailReveal(WorldReading start, Guid subject, WorldAnswer answer)
    {
        _start = start;
        _subject = subject;
        _answer = answer;
    }

    internal static WorldDetailReveal? Open(WorldReading state, Guid subject, Connection fact, bool confirmed, DateTimeOffset now)
    {
        if (!confirmed || state.Playback is not { AllowDetail: true })
        {
            return null;
        }
        var answer = WorldCompanion.OneDetail(state, subject, fact, now);
        return answer == null ? null : new(state, subject, answer);
    }

    internal void Close() => _closed = true;

    internal WorldAnswer? Display(WorldReading? state, DateTimeOffset now)
    {
        if (_closed || state == null || state.Playback != _start.Playback || state.Session != _start.Session ||
            state.Account != _start.Account || state.Position < _start.Position ||
            WorldCompanion.OneDetail(state, _subject, _answer.Fact, now) != _answer)
        {
            Close();
            return null;
        }
        return _answer;
    }
}

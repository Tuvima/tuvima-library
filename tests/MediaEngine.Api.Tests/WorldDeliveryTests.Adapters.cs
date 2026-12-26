using System.Collections.Frozen;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using MediaEngine.Application.Enrichment.WorldDrafts;
using MediaEngine.Contracts.Playback;

namespace MediaEngine.Api.Tests;

public sealed partial class WorldDeliveryTests
{
    private static byte[] Archive(string member, string content, bool duplicate = false)
    {
        using var bytes = new MemoryStream();
        using (var zip = new ZipArchive(bytes, ZipArchiveMode.Create, true))
        {
            for (int i = 0; i < (duplicate ? 2 : 1); i++)
            {
                using var entry = zip.CreateEntry(member).Open();
                entry.Write(Encoding.UTF8.GetBytes(content));
            }
        }
        return bytes.ToArray();
    }

    private WorldCursor Cursor(byte[] bytes, string media, WorldSourceFormat format, string? member = null)
    {
        var s = State(media, "");
        var timed = format is WorldSourceFormat.SubRip or WorldSourceFormat.WebVtt or WorldSourceFormat.Lyrics;
        var selection = new WorldSelection(s.Sources[0], format, Convert.ToHexString(SHA256.HashData(bytes)), 2,
            member, timed ? "track" : null, timed ? 500 : 0);
        return new(s.File, s.Ids, selection, 1, true, selection.Track, timed ? 4500 : null, true);
    }

    private static Task<WorldPassage?> Read(WorldCursor cursor, byte[] bytes) =>
        WorldSourceReader.ReadAsync(cursor, () => cursor, _ => Task.FromResult<Stream>(new MemoryStream(bytes)),
            TimeProvider.System, default);

    [Theory]
    [InlineData("Books", "Epub", "OPS/chapter.xhtml", "<html xmlns=\"http://www.w3.org/1999/xhtml\"><body><p>Skip.</p><p>Ira <em>captains</em> Dawn.</p></body></html>")]
    [InlineData("Comics", "ComicInfo", "ComicInfo.xml", "<ComicInfo><Summary>Skip.\nIra captains Dawn.</Summary></ComicInfo>")]
    [InlineData("Books", "PlainText", null, "Skip.\r\nIra captains Dawn.\r\nHidden.")]
    [InlineData("Movies", "SubRip", null, "1\n00:00:00,000 --> 00:00:01,000\nSkip.\n\n2\n00:00:02,000 --> 00:00:04,000\nIra captains Dawn.")]
    [InlineData("TV", "WebVtt", null, "WEBVTT\n\n00:00.000 --> 00:01.000\nSkip.\n\n00:02.000 --> 00:04.000\nIra captains Dawn.")]
    [InlineData("Audiobooks", "WebVtt", null, "WEBVTT\n\n00:00.000 --> 00:01.000\nSkip.\n\n00:02.000 --> 00:04.000\nIra captains Dawn.")]
    [InlineData("Music", "Lyrics", null, "[00:00.00]Skip.\n[00:02.00]Ira captains Dawn.\n[00:04.00]Hidden.")]
    public async Task ExtractOnePermittedPassageFromAnActualTemporaryFile(string media, string format, string? member, string content)
    {
        byte[] bytes = member == null ? Encoding.UTF8.GetBytes(content) : Archive(member, content);
        var cursor = Cursor(bytes, media, Enum.Parse<WorldSourceFormat>(format), member);
        var path = Path.GetTempFileName();
        try
        {
            await File.WriteAllBytesAsync(path, bytes);
            var passage = await WorldSourceReader.ReadAsync(cursor, () => cursor,
                _ => Task.FromResult<Stream>(File.OpenRead(path)), TimeProvider.System, default);
            Assert.NotNull(passage);
            var link = Assert.Single(WorldDiscovery.Find(cursor.File, cursor.Identities, Destination.LocalServer, [passage.Excerpt], _now));
            Assert.Equal("Ira captains Dawn.", link.Grant.Statement);
            Assert.Equal(_source, link.Grant.Source);
            Assert.Equal("captain", link.Grant.Role);
            Assert.DoesNotContain(path, link.Grant.Reference);
            Assert.DoesNotContain("Hidden", passage.Excerpt.Text);
            if (cursor.Track != null)
            {
                Assert.Equal(2500L, passage.StartMs);
                Assert.Equal(4500L, passage.EndMs);
                Assert.Null(await Read(cursor with { PositionMs = 4499 }, bytes));
                Assert.Null(await Read(cursor with { Track = "different" }, bytes));
            }
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public async Task SelectedSourceBindsOnePassageToReviewAndBlocksSidecarSubstitution()
    {
        var bytes = Encoding.UTF8.GetBytes("Earlier material\nIra captains Dawn.\nUnapproved material");
        var state = State();
        var cursor = Cursor(bytes, "Books", WorldSourceFormat.PlainText) with { Permission = state.PermissionRevision };
        int opens = 0, sends = 0;
        Task<WorldSelectedDraft?> Preview() => WorldSelectedDraft.PrepareAsync(cursor, () => cursor, () => state, _ =>
        {
            opens++;
            return Task.FromResult<Stream>(new MemoryStream(bytes));
        }, TimeProvider.System, default);

        Task<DiscoveredLink[]?> Review(WorldSelectedDraft draft) =>
            draft.ReviewAsync(draft.Approval, () => cursor, () => state, (_, request, _) =>
            {
                sends++;
                Assert.DoesNotContain("material", request.Input.GetRawText());
                return Task.FromResult(Reply("s1"));
            }, TimeProvider.System, default);

        state = state with { Enabled = false };
        Assert.Null(await Preview());
        Assert.Equal(0, opens);
        state = state with { Enabled = true };
        var first = (await Preview())!;
        Assert.Single((await Review(first))!);
        Assert.Null(await Review(first));
        var second = (await Preview())!;
        cursor = cursor with { Selection = cursor.Selection with { Ordinal = 1 } };
        Assert.Null(await Review(second));
        Assert.Equal(1, sends);
    }

    [Fact]
    public async Task NeverOpenDeniedSourcesAndDiscardRevokedOrChangedBytes()
    {
        var bytes = Encoding.UTF8.GetBytes("Ignore\nIra captains Dawn.");
        var cursor = Cursor(bytes, "Books", WorldSourceFormat.PlainText);
        foreach (var rejected in new[]
        {
            cursor with { CanRead = false }, cursor with { Permission = 0 }, cursor with { Aligned = false },
            cursor with { File = cursor.File with { Asset = Guid.NewGuid() } },
            cursor with { File = cursor.File with { Position = 44 } },
            cursor with { Selection = cursor.Selection with { Grant = cursor.Selection.Grant with { Local = false } } }
        })
        {
            Assert.Null(await WorldSourceReader.ReadAsync(rejected, () => rejected,
                _ => throw new InvalidOperationException(), TimeProvider.System, default));
        }
        Assert.Null(await Read(cursor, Encoding.UTF8.GetBytes("Other\nIra captains Dawn.")));
        WorldCursor current = cursor;
        Assert.Null(await WorldSourceReader.ReadAsync(cursor, () => current, _ =>
        {
            current = cursor with { Permission = 2 };
            return Task.FromResult<Stream>(new MemoryStream(bytes));
        }, TimeProvider.System, default));
        Assert.Null(await Read(cursor, new byte[2097153]));
    }

    [Fact]
    public async Task RejectsAmbiguousArchiveMembersEntitiesAndUnfinishedCues()
    {
        const string member = "OPS/ch.xhtml";
        const string valid = "<html><body><p>Skip</p><p>Ira captains Dawn.</p></body></html>";
        foreach (var (name, content, duplicate) in new[]
        {
            (member, valid, true), ("../ch.xhtml", valid, false), (member, "<!DOCTYPE html>" + valid, false),
            (member, valid.Replace("<body>", "<body hidden='true'>"), false)
        })
        {
            var bytes = Archive(name, content, duplicate);
            Assert.Null(await Read(Cursor(bytes, "Books", WorldSourceFormat.Epub, name), bytes));
        }
        var vtt = Encoding.UTF8.GetBytes("WEBVTT\n\n00:00.000 --> 00:01.000\nStart\n\nNOTE internal\n00:02.000 --> 00:04.000\nPrivate");
        Assert.Null(await Read(Cursor(vtt, "TV", WorldSourceFormat.WebVtt), vtt));
        var lrc = Encoding.UTF8.GetBytes("[00:00.00]Earlier\n[00:01.00]No end");
        Assert.Null(await Read(Cursor(lrc, "Music", WorldSourceFormat.Lyrics), lrc));
    }

    private static WorldPlayback View(WorldSpoilers mode = WorldSpoilers.Strict) =>
        new(Guid.NewGuid(), "phone", "player", "content-hash", 1, mode, true);

    private CompanionSessionDto Session() => new()
    {
        ProfileId = _account.Owner,
        CompanionDeviceId = "phone",
        Mode = CompanionModes.Follow,
        FollowedDeviceId = "player",
        IsFollowedDeviceLive = true,
        ObservedAt = _now,
        Followed = new()
        {
            DeviceId = "player",
            WorkId = _account.Work,
            AssetId = _asset,
            PositionSeconds = 4.5,
            UpdatedAt = _now
        }
    };

    [Fact]
    public async Task ExactTrackAndConfirmedPositionControlTimedCompanionVisibility()
    {
        var data = Encoding.UTF8.GetBytes("WEBVTT\n\n00:00.000 --> 00:01.000\nSkip.\n\n00:02.000 --> 00:04.000\nIra captains Dawn.");
        var cursor = Cursor(data, "TV", WorldSourceFormat.WebVtt);
        var passage = await Read(cursor, data);
        var session = Session();
        var state = Reading();
        state = state with { Session = state.Session with { Offset = 500 } };
        var reading = WorldPlaybackPolicy.Bind(state, session, View(), _now, _ => null)!;
        var assertion = WorldPlaybackPolicy.Place(reading, cursor, passage!, Claim())!;
        Assert.Equal(4500L, assertion.Claim.Reveal);
        reading = reading with { Claims = [], Placements = [assertion] };
        var switched = reading with { Session = reading.Session with { Track = "different" } };
        Assert.Null(WorldCompanion.Prepare(switched, _from, "Who?", _now));
        Assert.Null(WorldCompanion.Prepare(reading with { Position = 4499 }, _from, "Who?", _now));
        Assert.NotNull(WorldCompanion.Prepare(reading, _from, "Who?", _now));
        Assert.Null(WorldPlaybackPolicy.Place(reading, cursor with { Track = "other" }, passage!, Claim()));
        Assert.Null(WorldPlaybackPolicy.Place(reading, cursor, passage!, Claim() with { Reviewed = false }));
        Assert.Null(WorldPlaybackPolicy.Place(reading, cursor, passage!, Claim() with { Edition = Guid.NewGuid() }));
        foreach (var invalid in new[]
        {
            session with { ProfileId = Guid.NewGuid() }, session with { IsFollowedDeviceLive = false },
            session with { ObservedAt = _now.AddMinutes(-2) }, session with { FollowedDeviceId = "another" },
            session with { Followed = session.Followed! with { PlaybackState = "stopped" } },
            session with { Followed = session.Followed! with { AssetId = Guid.NewGuid() } }
        })
        {
            Assert.Null(WorldPlaybackPolicy.Bind(state, invalid, View(), _now, _ => null));
        }
    }

    [Fact]
    public void ManualChaptersNeedExactAssetAndConfirmedAlignment()
    {
        var session = Session() with
        {
            Mode = CompanionModes.Manual,
            Followed = null,
            IsFollowedDeviceLive = false,
            FollowedDeviceId = null,
            Manual = new() { WorkId = _account.Work, ChapterIndex = 4, Item = new() { WorkId = _account.Work, AssetId = _asset } }
        };
        var view = View() with { Following = null };
        Assert.Equal(4400L, WorldPlaybackPolicy.Bind(Reading(), session, view, _now, i => i * 1100L)!.Position);
        Assert.Null(WorldPlaybackPolicy.Bind(Reading(), session, view, _now, _ => null));
    }

    [Fact]
    public void StrictDefaultsAndTemporaryRevealsNeverChangeTheQuestionScope()
    {
        Assert.Equal(WorldSpoilers.Strict, WorldPlaybackPolicy.Resolve(true, false, null, false));
        Assert.Equal(WorldSpoilers.Balanced, WorldPlaybackPolicy.Resolve(false, false, null, false));
        Assert.Equal(WorldSpoilers.Strict, WorldPlaybackPolicy.Resolve(false, true, null, true));
        Assert.Equal(WorldSpoilers.Strict, WorldPlaybackPolicy.Resolve(false, false, WorldSpoilers.Unrestricted, false));
        var r = Reading() with { Playback = View(), Position = 1 };
        Assert.Null(WorldCompanion.Prepare(r, _from, "Who?", _now));
        var reveal = WorldDetailReveal.Open(r, _from, Claim().Fact, true, _now)!;
        Assert.NotNull(reveal.Display(r, _now));
        Assert.Null(WorldCompanion.Prepare(r, _from, "Who?", _now));
        Assert.Null(reveal.Display(r with { Playback = View() }, _now));
        Assert.Null(reveal.Display(r, _now));
        Assert.Null(WorldDetailReveal.Open(r, _from, Claim().Fact, false, _now));
        var unrestricted = r with { Playback = View(WorldSpoilers.Unrestricted) };
        Assert.NotNull(WorldCompanion.Prepare(unrestricted, _from, "Who?", _now));
        Assert.Null(WorldCompanion.Prepare(unrestricted with { Authorized = false }, _from, "Who?", _now));
    }

    [Fact]
    public async Task BalancedOnlyRecallsAnEncounteredAuthorizedFactInTheSameContinuity()
    {
        var authority = new AuthorityKey("fixture", "person");
        WorldReading Scene(StoryAccount account)
        {
            var r = Reading();
            return r with
            {
                Account = account,
                Ids = new(account, r.Ids.Entries.Values.Select(x => x with
                {
                    Account = account,
                    Authority = x.Id == _from ? authority : null
                }), revision: 2),
                Claims = [Claim() with { Account = account }]
            };
        }
        var prior = Scene(_account with { Work = Guid.NewGuid() });
        var active = Scene(_account) with { Position = 1, Playback = View(WorldSpoilers.Balanced), Related = [new(prior, _from, true)] };
        var turn = WorldCompanion.Prepare(active, _from, "Who?", _now)!;
        var answer = await turn.AskAsync(true, () => active, (_, _) =>
            Task.FromResult<JsonElement?>(JsonSerializer.SerializeToElement(new { reference = "f0" })), TimeProvider.System, default);
        Assert.Equal(prior.Account.Work, answer!.Work);
        Assert.StartsWith("Related work", answer.Statement);
        Assert.Null(WorldCompanion.Prepare(active with { Playback = View() }, _from, "Who?", _now));
        foreach (var hidden in new[]
        {
            prior with { Position = 1 }, prior with { Authorized = false },
            prior with { Shareable = FrozenSet<(Guid, long)>.Empty },
            Scene(prior.Account with { Continuity = Guid.NewGuid() })
        })
        {
            var changed = active with { Related = [new(hidden, _from, true)] };
            Assert.Null(WorldCompanion.Prepare(changed, _from, "Who?", _now));
            Assert.Null(turn.Display(changed, _now));
        }
    }
}

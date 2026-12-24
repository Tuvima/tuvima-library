using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using MediaEngine.Contracts.Authentication;
using MediaEngine.Web.Endpoints;
using MediaEngine.Web.Services.Configuration;
using MediaEngine.Web.Services.Integration;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace MediaEngine.Web.Tests;

public sealed class NativeApiForwarderTests
{
    [Theory]
    [InlineData("GET", "display/home", true, NativeApiForwardDecision.Forward)]
    [InlineData("DELETE", "devices/6f0c2a3e-0000-0000-0000-000000000000", true, NativeApiForwardDecision.Forward)]
    [InlineData("GET", "playback/6f0c2a3e-0000-0000-0000-000000000000/manifest", true, NativeApiForwardDecision.Forward)]
    [InlineData("GET", "stream/6f0c2a3e-0000-0000-0000-000000000000", true, NativeApiForwardDecision.Forward)]
    [InlineData("GET", "persons/6f0c2a3e-0000-0000-0000-000000000000/headshot", true, NativeApiForwardDecision.Forward)]
    [InlineData("GET", "library/portraits/x.jpg", true, NativeApiForwardDecision.Forward)]
    [InlineData("GET", "collections", true, NativeApiForwardDecision.Forward)]
    [InlineData("GET", "collections/playlists", true, NativeApiForwardDecision.Forward)]
    [InlineData("POST", "playlists/edit", true, NativeApiForwardDecision.Forward)]
    [InlineData("POST", "music/radio", true, NativeApiForwardDecision.Forward)]
    [InlineData("POST", "music/radio", false, NativeApiForwardDecision.Unauthorized)]
    [InlineData("POST", "playlists/edit", false, NativeApiForwardDecision.Unauthorized)]
    [InlineData("GET", "playlists/edit", true, NativeApiForwardDecision.NotFound)]
    [InlineData("GET", "collections/6f0c2a3e-0000-0000-0000-000000000000", true, NativeApiForwardDecision.Forward)]
    [InlineData("GET", "collections/6f0c2a3e-0000-0000-0000-000000000000/items", true, NativeApiForwardDecision.Forward)]
    [InlineData("GET", "universe/Q1234", true, NativeApiForwardDecision.Forward)]
    [InlineData("POST", "oauth/device_authorization", false, NativeApiForwardDecision.Forward)]
    [InlineData("POST", "oauth/token", false, NativeApiForwardDecision.Forward)]
    // No token: every action except starting pairing is refused locally.
    [InlineData("GET", "display/home", false, NativeApiForwardDecision.Unauthorized)]
    [InlineData("GET", "devices", false, NativeApiForwardDecision.Unauthorized)]
    // Paired-app writes that belong to the device's own profile.
    [InlineData("PUT", "progress/6f0c2a3e-0000-0000-0000-000000000000", true, NativeApiForwardDecision.Forward)]
    [InlineData("PUT", "profile-state/saved/work/6f0c2a3e-0000-0000-0000-000000000000", true, NativeApiForwardDecision.Forward)]
    [InlineData("GET", "watch-together/invites", true, NativeApiForwardDecision.Forward)]
    [InlineData("POST", "watch-together/sessions/6f0c2a3e-0000-0000-0000-000000000000/join", true, NativeApiForwardDecision.Forward)]
    [InlineData("POST", "watch-together/sessions/6f0c2a3e-0000-0000-0000-000000000000/report", true, NativeApiForwardDecision.Forward)]
    [InlineData("POST", "watch-together/sessions/6f0c2a3e-0000-0000-0000-000000000000/chat/seat", true, NativeApiForwardDecision.Forward)]
    [InlineData("PUT", "watch-together/chat/card", true, NativeApiForwardDecision.Forward)]
    [InlineData("GET", "watch-together/invites", false, NativeApiForwardDecision.Unauthorized)]
    [InlineData("POST", "watch-together/sessions", true, NativeApiForwardDecision.NotFound)]
    [InlineData("POST", "watch-together/sessions/6f0c2a3e-0000-0000-0000-000000000000/invite", true, NativeApiForwardDecision.NotFound)]
    [InlineData("POST", "watch-together/sessions/6f0c2a3e-0000-0000-0000-000000000000/chat/removals", true, NativeApiForwardDecision.NotFound)]
    [InlineData("PUT", "watch-together/settings/6f0c2a3e-0000-0000-0000-000000000000", true, NativeApiForwardDecision.NotFound)]
    [InlineData("POST", "player/command", true, NativeApiForwardDecision.Forward)]
    [InlineData("PUT", "devices/current/capabilities", true, NativeApiForwardDecision.Forward)]
    [InlineData("GET", "devices/current/profiles", true, NativeApiForwardDecision.Forward)]
    [InlineData("POST", "devices/current/switch-profile", true, NativeApiForwardDecision.Forward)]
    [InlineData("POST", "devices/current/switch-profile", false, NativeApiForwardDecision.Unauthorized)]
    // Only that one POST on devices is open; no other device write goes through.
    [InlineData("POST", "devices/current/capabilities", true, NativeApiForwardDecision.NotFound)]
    [InlineData("POST", "devices/current/switch-profile/x", true, NativeApiForwardDecision.NotFound)]
    [InlineData("POST", "devices", true, NativeApiForwardDecision.NotFound)]
    // The device's offline download list: list and report on the collection, forget one by variant id, nothing else.
    [InlineData("GET", "devices/current/downloads", true, NativeApiForwardDecision.Forward)]
    [InlineData("GET", "devices/current/downloads", false, NativeApiForwardDecision.Unauthorized)]
    [InlineData("POST", "devices/current/downloads", true, NativeApiForwardDecision.Forward)]
    [InlineData("POST", "devices/current/downloads", false, NativeApiForwardDecision.Unauthorized)]
    [InlineData("DELETE", "devices/current/downloads/photos/6f0c2a3e-0000-0000-0000-000000000000", true, NativeApiForwardDecision.Forward)]
    [InlineData("DELETE", "devices/current/downloads/photos/6f0c2a3e-0000-0000-0000-000000000000", false, NativeApiForwardDecision.Unauthorized)]
    [InlineData("POST", "devices/current/downloads/photos/6f0c2a3e-0000-0000-0000-000000000000", true, NativeApiForwardDecision.NotFound)]
    [InlineData("POST", "devices/current/downloads/photos", true, NativeApiForwardDecision.NotFound)]
    [InlineData("DELETE", "devices/current/downloads/6f0c2a3e-0000-0000-0000-000000000000", true, NativeApiForwardDecision.Forward)]
    [InlineData("DELETE", "devices/current/downloads/6f0c2a3e-0000-0000-0000-000000000000", false, NativeApiForwardDecision.Unauthorized)]
    [InlineData("POST", "devices/current/downloads/6f0c2a3e-0000-0000-0000-000000000000", true, NativeApiForwardDecision.NotFound)]
    [InlineData("POST", "devices/current/downloads/extra", true, NativeApiForwardDecision.NotFound)]
    [InlineData("POST", "devices/current/downloads/", true, NativeApiForwardDecision.NotFound)]
    [InlineData("GET", "devices/current/playback-preferences", true, NativeApiForwardDecision.Forward)]
    [InlineData("GET", "devices/current/playback-preferences", false, NativeApiForwardDecision.Unauthorized)]
    [InlineData("GET", "details/show/6f0c2a3e-0000-0000-0000-000000000000/next-episodes", true, NativeApiForwardDecision.Forward)]
    [InlineData("POST", "details/show/6f0c2a3e-0000-0000-0000-000000000000/next-episodes", true, NativeApiForwardDecision.NotFound)]
    [InlineData("POST", "stream/6f0c2a3e-0000-0000-0000-000000000000/text-tracks/6f0c2a3e-0000-0000-0000-000000000000/preferred", true, NativeApiForwardDecision.Forward)]
    [InlineData("GET", "stream/6f0c2a3e-0000-0000-0000-000000000000/text-tracks/alternatives", true, NativeApiForwardDecision.Forward)]
    [InlineData("GET", "stream/6f0c2a3e-0000-0000-0000-000000000000/text-tracks/alternatives/preview", true, NativeApiForwardDecision.Forward)]
    [InlineData("GET", "stream/6f0c2a3e-0000-0000-0000-000000000000/text-tracks/sources", true, NativeApiForwardDecision.Forward)]
    [InlineData("POST", "stream/6f0c2a3e-0000-0000-0000-000000000000/text-tracks/alternatives/choose", true, NativeApiForwardDecision.Forward)]
    [InlineData("POST", "stream/6f0c2a3e-0000-0000-0000-000000000000/text-tracks/alternatives/choose", false, NativeApiForwardDecision.Unauthorized)]
    [InlineData("POST", "stream/6f0c2a3e-0000-0000-0000-000000000000/text-tracks/6f0c2a3e-0000-0000-0000-000000000000/wrong", true, NativeApiForwardDecision.NotFound)]
    [InlineData("POST", "playback/6f0c2a3e-0000-0000-0000-000000000000/encode", true, NativeApiForwardDecision.Forward)]
    // Casting: only the phone's POST to start a session. The TV's secret-link routes are not part of /api/v1, and no GET or other write exists.
    [InlineData("POST", "playback/6f0c2a3e-0000-0000-0000-000000000000/failure", true, NativeApiForwardDecision.Forward)]
    [InlineData("POST", "playback/6f0c2a3e-0000-0000-0000-000000000000/failure", false, NativeApiForwardDecision.Unauthorized)]
    [InlineData("GET", "playback/6f0c2a3e-0000-0000-0000-000000000000/failure", true, NativeApiForwardDecision.NotFound)]
    [InlineData("PUT", "playback/browser-capabilities", true, NativeApiForwardDecision.NotFound)]
    [InlineData("GET", "playback/video-options", true, NativeApiForwardDecision.Forward)]
    [InlineData("PUT", "playback/video-options", true, NativeApiForwardDecision.Forward)]
    [InlineData("PUT", "playback/video-options", false, NativeApiForwardDecision.Unauthorized)]
    [InlineData("DELETE", "playback/video-options", true, NativeApiForwardDecision.NotFound)]
    [InlineData("POST", "playback/6f0c2a3e-0000-0000-0000-000000000000/cast", true, NativeApiForwardDecision.Forward)]
    [InlineData("POST", "playback/6f0c2a3e-0000-0000-0000-000000000000/cast", false, NativeApiForwardDecision.Unauthorized)]
    [InlineData("GET", "playback/6f0c2a3e-0000-0000-0000-000000000000/cast", true, NativeApiForwardDecision.NotFound)]
    [InlineData("PUT", "playback/6f0c2a3e-0000-0000-0000-000000000000/cast", true, NativeApiForwardDecision.NotFound)]
    [InlineData("POST", "playback/6f0c2a3e-0000-0000-0000-000000000000/cast/extra", true, NativeApiForwardDecision.NotFound)]
    [InlineData("POST", "playback/notaguid/cast", true, NativeApiForwardDecision.NotFound)]
    [InlineData("GET", "player/audiobooks/6f0c2a3e-0000-0000-0000-000000000000/chapter-overrides", true, NativeApiForwardDecision.Forward)]
    // The app door passes only the browse routes of display/. The artwork workspace (raw artwork over every Work and Collection) and every other
    // display/ shape is answered locally as not found.
    [InlineData("GET", "display/browse", true, NativeApiForwardDecision.Forward)]
    [InlineData("GET", "display/browse", false, NativeApiForwardDecision.Unauthorized)]
    [InlineData("GET", "display/continue", true, NativeApiForwardDecision.Forward)]
    [InlineData("GET", "display/continue", false, NativeApiForwardDecision.Unauthorized)]
    [InlineData("GET", "display/recent", true, NativeApiForwardDecision.Forward)]
    [InlineData("GET", "display/recent", false, NativeApiForwardDecision.Unauthorized)]
    [InlineData("GET", "display/search", true, NativeApiForwardDecision.Forward)]
    [InlineData("GET", "display/search", false, NativeApiForwardDecision.Unauthorized)]
    [InlineData("GET", "display/contributor-shelves", true, NativeApiForwardDecision.Forward)]
    [InlineData("GET", "display/contributor-shelves", false, NativeApiForwardDecision.Unauthorized)]
    [InlineData("GET", "display/grids/personal/my-list", true, NativeApiForwardDecision.Forward)]
    [InlineData("GET", "display/grids/personal/my-list", false, NativeApiForwardDecision.Unauthorized)]
    [InlineData("HEAD", "display/grids/personal/my-list", true, NativeApiForwardDecision.NotFound)]
    [InlineData("POST", "display/grids/personal/my-list", true, NativeApiForwardDecision.NotFound)]
    [InlineData("PUT", "display/grids/personal/my-list", true, NativeApiForwardDecision.NotFound)]
    [InlineData("DELETE", "display/grids/personal/my-list", true, NativeApiForwardDecision.NotFound)]
    [InlineData("GET", "display/grids", true, NativeApiForwardDecision.NotFound)]
    [InlineData("GET", "display/grids/personal", true, NativeApiForwardDecision.NotFound)]
    [InlineData("GET", "display/grids/personal/liked", true, NativeApiForwardDecision.NotFound)]
    [InlineData("GET", "display/grids/watch/recently-added", true, NativeApiForwardDecision.NotFound)]
    [InlineData("GET", "display/grids/personal/my-list/", true, NativeApiForwardDecision.NotFound)]
    [InlineData("GET", "display/grids/personal/my-list/x", true, NativeApiForwardDecision.NotFound)]
    [InlineData("GET", "display/shelves/continue", true, NativeApiForwardDecision.Forward)]
    [InlineData("GET", "display/shelves/continue", false, NativeApiForwardDecision.Unauthorized)]
    [InlineData("GET", "display/shelves/recently-added", true, NativeApiForwardDecision.Forward)]
    [InlineData("GET", "display/shelves/recently-added", false, NativeApiForwardDecision.Unauthorized)]
    [InlineData("GET", "display/groups/6f0c2a3e-0000-0000-0000-000000000000", true, NativeApiForwardDecision.Forward)]
    [InlineData("GET", "display/groups/6f0c2a3e-0000-0000-0000-000000000000", false, NativeApiForwardDecision.Unauthorized)]
    [InlineData("GET", "display/artwork/media-assets/6f0c2a3e-0000-0000-0000-000000000000/effective-cover", true, NativeApiForwardDecision.Forward)]
    [InlineData("GET", "display/artwork/media-assets/6f0c2a3e-0000-0000-0000-000000000000/effective-cover", false, NativeApiForwardDecision.Unauthorized)]
    [InlineData("GET", "display/artwork", true, NativeApiForwardDecision.NotFound)]
    [InlineData("GET", "display/artwork/", true, NativeApiForwardDecision.NotFound)]
    [InlineData("GET", "display/artwork/assets", true, NativeApiForwardDecision.NotFound)]
    [InlineData("GET", "display/artwork/assets/", true, NativeApiForwardDecision.NotFound)]
    [InlineData("GET", "display/artwork/assets/6f0c2a3e-0000-0000-0000-000000000000/content", true, NativeApiForwardDecision.NotFound)]
    [InlineData("GET", "display/artwork/assets/6f0c2a3e-0000-0000-0000-000000000000/content/x", true, NativeApiForwardDecision.NotFound)]
    [InlineData("GET", "display/artwork/universes/6f0c2a3e-0000-0000-0000-000000000000/entities", true, NativeApiForwardDecision.NotFound)]
    [InlineData("GET", "display/artwork/entities/work/6f0c2a3e-0000-0000-0000-000000000000", true, NativeApiForwardDecision.NotFound)]
    [InlineData("GET", "display/artwork/works/6f0c2a3e-0000-0000-0000-000000000000/effective", true, NativeApiForwardDecision.NotFound)]
    [InlineData("GET", "display/artwork/media-assets/6f0c2a3e-0000-0000-0000-000000000000", true, NativeApiForwardDecision.NotFound)]
    [InlineData("GET", "display/artwork/media-assets/6f0c2a3e-0000-0000-0000-000000000000/effective-cover/x", true, NativeApiForwardDecision.NotFound)]
    [InlineData("GET", "display/artwork/media-assets/6f0c2a3e-0000-0000-0000-000000000000/effective-cover/", true, NativeApiForwardDecision.NotFound)]
    [InlineData("GET", "display/artwork/media-assets/notaguid/effective-cover", true, NativeApiForwardDecision.NotFound)]
    [InlineData("GET", "display/artwork/media-assets/6f0c2a3e000000000000000000000000/effective-cover", true, NativeApiForwardDecision.NotFound)]
    [InlineData("GET", "display/home/", true, NativeApiForwardDecision.NotFound)]
    [InlineData("GET", "display/home/x", true, NativeApiForwardDecision.NotFound)]
    [InlineData("GET", "display/browse/extra", true, NativeApiForwardDecision.NotFound)]
    [InlineData("GET", "display/shelves", true, NativeApiForwardDecision.NotFound)]
    [InlineData("GET", "display/shelves/", true, NativeApiForwardDecision.NotFound)]
    [InlineData("GET", "display/shelves/a/b", true, NativeApiForwardDecision.NotFound)]
    [InlineData("GET", "display/groups", true, NativeApiForwardDecision.NotFound)]
    [InlineData("GET", "display/groups/notaguid", true, NativeApiForwardDecision.NotFound)]
    [InlineData("GET", "display/groups/6f0c2a3e-0000-0000-0000-000000000000/x", true, NativeApiForwardDecision.NotFound)]
    [InlineData("GET", "display/", true, NativeApiForwardDecision.NotFound)]
    [InlineData("GET", "display", true, NativeApiForwardDecision.NotFound)]
    [InlineData("GET", "display/unknown", true, NativeApiForwardDecision.NotFound)]
    [InlineData("GET", "display/artwork/%2e%2e/home", true, NativeApiForwardDecision.NotFound)]
    [InlineData("GET", "display/%2e%2e/artwork", true, NativeApiForwardDecision.NotFound)]
    [InlineData("GET", "display/artwork/assets%2fx", true, NativeApiForwardDecision.NotFound)]
    [InlineData("GET", "display/artwork/./assets", true, NativeApiForwardDecision.NotFound)]
    [InlineData("GET", "display/artwork/../home", true, NativeApiForwardDecision.NotFound)]
    [InlineData("GET", "display/home/../artwork/assets", true, NativeApiForwardDecision.NotFound)]
    [InlineData("GET", "display/artwork/assets/6f0c2a3e-0000-0000-0000-000000000000/%2e%2e/content", true, NativeApiForwardDecision.NotFound)]
    [InlineData("GET", "display/artwork?entityKind=media&search=a", true, NativeApiForwardDecision.NotFound)]
    [InlineData("GET", "display/Artwork", true, NativeApiForwardDecision.NotFound)]
    [InlineData("GET", "display/ARTWORK/assets", true, NativeApiForwardDecision.NotFound)]
    [InlineData("GET", "display/artwork/assets", false, NativeApiForwardDecision.NotFound)]
    [InlineData("HEAD", "display/artwork/assets/6f0c2a3e-0000-0000-0000-000000000000/content", true, NativeApiForwardDecision.NotFound)]
    [InlineData("HEAD", "display/artwork", true, NativeApiForwardDecision.NotFound)]
    [InlineData("POST", "display/artwork/assets", true, NativeApiForwardDecision.NotFound)]
    [InlineData("PUT", "display/artwork/assets", true, NativeApiForwardDecision.NotFound)]
    [InlineData("DELETE", "display/artwork/assets", true, NativeApiForwardDecision.NotFound)]
    // Linked person and entity art is served as /stream/artwork/{id} (catalogue-checked), which the door passes; the admin-only content route it replaced is not.
    [InlineData("GET", "stream/artwork/6f0c2a3e-0000-0000-0000-000000000000", true, NativeApiForwardDecision.Forward)]
    [InlineData("GET", "stream/entity/person/6f0c2a3e-0000-0000-0000-000000000000/cover", true, NativeApiForwardDecision.Forward)]
    // Devices: only the anchored routes the apps call. A device can list itself, sign itself out, report capabilities, list and
    // switch profiles, and keep its download list; nothing else under devices/ goes through.
    [InlineData("GET", "devices", true, NativeApiForwardDecision.Forward)]
    [InlineData("DELETE", "devices/6f0c2a3e-0000-0000-0000-000000000000", false, NativeApiForwardDecision.Unauthorized)]
    [InlineData("PUT", "devices/current/capabilities", false, NativeApiForwardDecision.Unauthorized)]
    [InlineData("GET", "devices/current/profiles", false, NativeApiForwardDecision.Unauthorized)]
    [InlineData("GET", "devices/current", true, NativeApiForwardDecision.NotFound)]
    [InlineData("GET", "devices/6f0c2a3e-0000-0000-0000-000000000000", true, NativeApiForwardDecision.NotFound)]
    [InlineData("PUT", "devices/current/backup-profile", true, NativeApiForwardDecision.NotFound)]
    [InlineData("GET", "devices/current/backup-profile", true, NativeApiForwardDecision.NotFound)]
    [InlineData("DELETE", "devices/current/backup-profile", true, NativeApiForwardDecision.NotFound)]
    [InlineData("DELETE", "devices/current", true, NativeApiForwardDecision.NotFound)]
    [InlineData("DELETE", "devices", true, NativeApiForwardDecision.NotFound)]
    [InlineData("DELETE", "devices/", true, NativeApiForwardDecision.NotFound)]
    [InlineData("DELETE", "devices/notaguid", true, NativeApiForwardDecision.NotFound)]
    [InlineData("DELETE", "devices/6f0c2a3e000000000000000000000000", true, NativeApiForwardDecision.NotFound)]
    [InlineData("DELETE", "devices/{6f0c2a3e-0000-0000-0000-000000000000}", true, NativeApiForwardDecision.NotFound)]
    [InlineData("DELETE", "devices/6f0c2a3e-0000-0000-0000-000000000000/x", true, NativeApiForwardDecision.NotFound)]
    [InlineData("DELETE", "devices/6f0c2a3e-0000-0000-0000-000000000000/", true, NativeApiForwardDecision.NotFound)]
    [InlineData("DELETE", "devices/current/downloads", true, NativeApiForwardDecision.NotFound)]
    [InlineData("DELETE", "devices/current/downloads/notaguid", true, NativeApiForwardDecision.NotFound)]
    [InlineData("PUT", "devices/6f0c2a3e-0000-0000-0000-000000000000", true, NativeApiForwardDecision.NotFound)]
    [InlineData("PUT", "devices", true, NativeApiForwardDecision.NotFound)]
    [InlineData("PUT", "devices/current", true, NativeApiForwardDecision.NotFound)]
    [InlineData("PUT", "devices/current/profiles", true, NativeApiForwardDecision.NotFound)]
    [InlineData("PUT", "devices/current/playback-preferences", true, NativeApiForwardDecision.NotFound)]
    [InlineData("POST", "devices/current/playback-preferences", true, NativeApiForwardDecision.NotFound)]
    [InlineData("PATCH", "devices/current/playback-preferences", true, NativeApiForwardDecision.NotFound)]
    [InlineData("DELETE", "devices/current/playback-preferences", true, NativeApiForwardDecision.NotFound)]
    [InlineData("HEAD", "devices/current/playback-preferences", true, NativeApiForwardDecision.NotFound)]
    [InlineData("GET", "devices/current/playback-preferences/", true, NativeApiForwardDecision.NotFound)]
    [InlineData("GET", "devices/current/playback-preferences/6f0c2a3e-0000-0000-0000-000000000000", true, NativeApiForwardDecision.NotFound)]
    [InlineData("GET", "devices/6f0c2a3e-0000-0000-0000-000000000000/playback-preferences", true, NativeApiForwardDecision.NotFound)]
    [InlineData("GET", "profiles/6f0c2a3e-0000-0000-0000-000000000000/settings/playback", true, NativeApiForwardDecision.NotFound)]
    [InlineData("PUT", "profiles/6f0c2a3e-0000-0000-0000-000000000000/settings/playback", true, NativeApiForwardDecision.NotFound)]
    [InlineData("POST", "devices/current/profiles", true, NativeApiForwardDecision.NotFound)]
    [InlineData("GET", "devices/current/capabilities", true, NativeApiForwardDecision.NotFound)]
    [InlineData("PUT", "devices/current/capabilities/x", true, NativeApiForwardDecision.NotFound)]
    [InlineData("GET", "devices/current/profiles/x", true, NativeApiForwardDecision.NotFound)]
    [InlineData("GET", "devices/", true, NativeApiForwardDecision.NotFound)]
    [InlineData("GET", "devices/current/", true, NativeApiForwardDecision.NotFound)]
    [InlineData("GET", "devices/current/downloads/x", true, NativeApiForwardDecision.NotFound)]
    [InlineData("GET", "devices/current/downloads/6f0c2a3e-0000-0000-0000-000000000000", true, NativeApiForwardDecision.NotFound)]
    [InlineData("GET", "devices/current/downloads/photos", true, NativeApiForwardDecision.NotFound)]
    [InlineData("PUT", "devices/current/downloads", true, NativeApiForwardDecision.NotFound)]
    [InlineData("PUT", "devices/current/switch-profile", true, NativeApiForwardDecision.NotFound)]
    [InlineData("GET", "devices/%2e%2e/health/ready", true, NativeApiForwardDecision.NotFound)]
    [InlineData("GET", "devices/../health/ready", true, NativeApiForwardDecision.NotFound)]
    [InlineData("GET", "devices/./current/profiles", true, NativeApiForwardDecision.NotFound)]
    [InlineData("DELETE", "devices/6f0c2a3e-0000-0000-0000-000000000000/../6f0c2a3e-0000-0000-0000-000000000000", true, NativeApiForwardDecision.NotFound)]
    [InlineData("GET", "devicesx", true, NativeApiForwardDecision.NotFound)]
    [InlineData("GET", "xdevices", true, NativeApiForwardDecision.NotFound)]
    [InlineData("HEAD", "devices", true, NativeApiForwardDecision.NotFound)]
    [InlineData("HEAD", "devices/current/profiles", true, NativeApiForwardDecision.NotFound)]
    [InlineData("PATCH", "devices/current/capabilities", true, NativeApiForwardDecision.NotFound)]
    [InlineData("GET", "devices/current/profiles?x=1", true, NativeApiForwardDecision.NotFound)]
    // Administrator-level edits stay out of reach, even for a paired administrator's phone.
    [InlineData("GET", "persons/6f0c2a3e-0000-0000-0000-000000000000/editor", true, NativeApiForwardDecision.NotFound)]
    [InlineData("PUT", "persons/6f0c2a3e-0000-0000-0000-000000000000/editor", true, NativeApiForwardDecision.NotFound)]
    [InlineData("POST", "persons/6f0c2a3e-0000-0000-0000-000000000000/artwork/headshot", true, NativeApiForwardDecision.NotFound)]
    [InlineData("POST", "display/artwork/entities/work/6f0c2a3e-0000-0000-0000-000000000000/from-url", true, NativeApiForwardDecision.NotFound)]
    [InlineData("POST", "display/artwork/entities/work/6f0c2a3e-0000-0000-0000-000000000000/upload", true, NativeApiForwardDecision.NotFound)]
    [InlineData("POST", "display/artwork/entities/work/6f0c2a3e-0000-0000-0000-000000000000/links", true, NativeApiForwardDecision.NotFound)]
    [InlineData("DELETE", "display/artwork/links/6f0c2a3e-0000-0000-0000-000000000000", true, NativeApiForwardDecision.NotFound)]
    [InlineData("PUT", "details/work/6f0c2a3e-0000-0000-0000-000000000000/sequence-default", true, NativeApiForwardDecision.NotFound)]
    [InlineData("POST", "player/audiobooks/6f0c2a3e-0000-0000-0000-000000000000/chapter-overrides", true, NativeApiForwardDecision.NotFound)]
    [InlineData("DELETE", "player/audiobooks/6f0c2a3e-0000-0000-0000-000000000000/chapter-overrides/6f0c2a3e-0000-0000-0000-000000000000/3", true, NativeApiForwardDecision.NotFound)]
    [InlineData("GET", "playback/diagnostics", true, NativeApiForwardDecision.NotFound)]
    [InlineData("POST", "stream/6f0c2a3e-0000-0000-0000-000000000000/text-tracks/import", true, NativeApiForwardDecision.NotFound)]
    [InlineData("POST", "stream/6f0c2a3e-0000-0000-0000-000000000000/text-tracks/refresh", true, NativeApiForwardDecision.NotFound)]
    [InlineData("PUT", "display/home", true, NativeApiForwardDecision.NotFound)]
    // Collections and Universes are read-only for apps: no write, no authoring or lore routes, nothing beyond the three read shapes.
    [InlineData("GET", "collections", false, NativeApiForwardDecision.Unauthorized)]
    [InlineData("GET", "collections/playlists", false, NativeApiForwardDecision.Unauthorized)]
    [InlineData("POST", "collections/playlists", true, NativeApiForwardDecision.NotFound)]
    [InlineData("PUT", "collections/playlists", true, NativeApiForwardDecision.NotFound)]
    [InlineData("DELETE", "collections/playlists", true, NativeApiForwardDecision.NotFound)]
    [InlineData("GET", "collections/playlists/items", true, NativeApiForwardDecision.NotFound)]
    [InlineData("GET", "collections/playlists/6f0c2a3e-0000-0000-0000-000000000000", true, NativeApiForwardDecision.NotFound)]
    [InlineData("POST", "collections", true, NativeApiForwardDecision.NotFound)]
    [InlineData("POST", "collections/6f0c2a3e-0000-0000-0000-000000000000/items", true, NativeApiForwardDecision.NotFound)]
    [InlineData("DELETE", "collections/6f0c2a3e-0000-0000-0000-000000000000/items/6f0c2a3e-0000-0000-0000-000000000001", true, NativeApiForwardDecision.NotFound)]
    [InlineData("PUT", "collections/6f0c2a3e-0000-0000-0000-000000000000/items/reorder", true, NativeApiForwardDecision.NotFound)]
    [InlineData("GET", "collections/6f0c2a3e-0000-0000-0000-000000000000/personal-media", true, NativeApiForwardDecision.NotFound)]
    [InlineData("GET", "collections/managed", true, NativeApiForwardDecision.NotFound)]
    [InlineData("GET", "collections/6f0c2a3e-0000-0000-0000-000000000000/artwork/poster", true, NativeApiForwardDecision.NotFound)]
    [InlineData("PUT", "universe/Q1234", true, NativeApiForwardDecision.NotFound)]
    [InlineData("GET", "universe/Q1234/graph", true, NativeApiForwardDecision.NotFound)]
    [InlineData("GET", "universe/Q1234/lore-sources", true, NativeApiForwardDecision.NotFound)]
    [InlineData("GET", "universes", true, NativeApiForwardDecision.NotFound)]
    // The same blocks hold however the ID is written: no dashes, braces, uppercase, or not an ID at all.
    [InlineData("PUT", "persons/6f0c2a3e000000000000000000000000/editor", true, NativeApiForwardDecision.NotFound)]
    [InlineData("PUT", "persons/{6f0c2a3e-0000-0000-0000-000000000000}/editor", true, NativeApiForwardDecision.NotFound)]
    [InlineData("GET", "persons/6F0C2A3E000000000000000000000000/editor", true, NativeApiForwardDecision.NotFound)]
    [InlineData("PUT", "persons/anything/editor", true, NativeApiForwardDecision.NotFound)]
    [InlineData("POST", "player/audiobooks/6f0c2a3e000000000000000000000000/chapter-overrides", true, NativeApiForwardDecision.NotFound)]
    [InlineData("DELETE", "player/audiobooks/{6f0c2a3e-0000-0000-0000-000000000000}/chapter-overrides/6f0c2a3e000000000000000000000001/3", true, NativeApiForwardDecision.NotFound)]
    [InlineData("GET", "player/audiobooks/6f0c2a3e000000000000000000000000/chapter-overrides", true, NativeApiForwardDecision.Forward)]
    // Photos and personal videos: exactly the twelve GET routes of /api/v1/view, read-only.
    [InlineData("GET", "view/timeline", true, NativeApiForwardDecision.Forward)]
    [InlineData("GET", "view/galleries", true, NativeApiForwardDecision.Forward)]
    [InlineData("GET", "view/galleries/6f0c2a3e-0000-0000-0000-000000000000/items", true, NativeApiForwardDecision.Forward)]
    [InlineData("GET", "view/people", true, NativeApiForwardDecision.Forward)]
    [InlineData("GET", "view/people/ana/items", true, NativeApiForwardDecision.Forward)]
    [InlineData("GET", "view/places", true, NativeApiForwardDecision.Forward)]
    [InlineData("GET", "view/places/paris@48.9,2.4/items", true, NativeApiForwardDecision.Forward)]
    [InlineData("GET", "view/places/paris@48.9,2.4/items", false, NativeApiForwardDecision.Unauthorized)]
    [InlineData("GET", "view/items/6f0c2a3e-0000-0000-0000-000000000000", true, NativeApiForwardDecision.Forward)]
    [InlineData("GET", "view/items/6f0c2a3e-0000-0000-0000-000000000000/thumbnail", true, NativeApiForwardDecision.Forward)]
    [InlineData("GET", "view/items/6f0c2a3e-0000-0000-0000-000000000000/preview", true, NativeApiForwardDecision.Forward)]
    [InlineData("GET", "view/items/6f0c2a3e-0000-0000-0000-000000000000/original", true, NativeApiForwardDecision.Forward)]
    [InlineData("GET", "view/items/6f0c2a3e-0000-0000-0000-000000000000/playback", true, NativeApiForwardDecision.Forward)]
    [InlineData("GET", "view/timeline", false, NativeApiForwardDecision.Unauthorized)]
    [InlineData("GET", "view/items/6f0c2a3e-0000-0000-0000-000000000000/original", false, NativeApiForwardDecision.Unauthorized)]
    // No write verb and no HEAD on any of them.
    [InlineData("POST", "view/timeline", true, NativeApiForwardDecision.NotFound)]
    [InlineData("POST", "view/galleries", true, NativeApiForwardDecision.NotFound)]
    [InlineData("PUT", "view/items/6f0c2a3e-0000-0000-0000-000000000000", true, NativeApiForwardDecision.NotFound)]
    [InlineData("PATCH", "view/items/6f0c2a3e-0000-0000-0000-000000000000", true, NativeApiForwardDecision.NotFound)]
    [InlineData("DELETE", "view/items/6f0c2a3e-0000-0000-0000-000000000000", true, NativeApiForwardDecision.NotFound)]
    [InlineData("POST", "view/items/6f0c2a3e-0000-0000-0000-000000000000/original", true, NativeApiForwardDecision.NotFound)]
    [InlineData("POST", "view/people/ana/items", true, NativeApiForwardDecision.NotFound)]
    [InlineData("POST", "view/places/paris@48.9,2.4/items", true, NativeApiForwardDecision.NotFound)]
    [InlineData("HEAD", "view/places/paris@48.9,2.4/items", true, NativeApiForwardDecision.NotFound)]
    [InlineData("HEAD", "view/timeline", true, NativeApiForwardDecision.NotFound)]
    [InlineData("HEAD", "view/items/6f0c2a3e-0000-0000-0000-000000000000/original", true, NativeApiForwardDecision.NotFound)]
    [InlineData("PUT", "view/backup/progress", true, NativeApiForwardDecision.Forward)]
    [InlineData("PUT", "view/backup/progress", false, NativeApiForwardDecision.Unauthorized)]
    [InlineData("GET", "view/backup/progress", true, NativeApiForwardDecision.NotFound)]
    [InlineData("GET", "view/backup", true, NativeApiForwardDecision.Forward)]
    [InlineData("PUT", "view/backup", true, NativeApiForwardDecision.Forward)]
    [InlineData("POST", "view/transfers", true, NativeApiForwardDecision.Forward)]
    [InlineData("GET", "view/transfers/6f0c2a3e-0000-0000-0000-000000000000", true, NativeApiForwardDecision.Forward)]
    [InlineData("PUT", "view/transfers/6f0c2a3e-0000-0000-0000-000000000000", true, NativeApiForwardDecision.Forward)]
    [InlineData("DELETE", "view/transfers/6f0c2a3e-0000-0000-0000-000000000000", true, NativeApiForwardDecision.Forward)]
    [InlineData("POST", "view/transfers/6f0c2a3e-0000-0000-0000-000000000000/complete", true, NativeApiForwardDecision.Forward)]
    [InlineData("PUT", "view/backup", false, NativeApiForwardDecision.Unauthorized)]
    [InlineData("POST", "view/transfers", false, NativeApiForwardDecision.Unauthorized)]
    [InlineData("PUT", "view/transfers/6f0c2a3e-0000-0000-0000-000000000000", false, NativeApiForwardDecision.Unauthorized)]
    [InlineData("DELETE", "view/backup", true, NativeApiForwardDecision.NotFound)]
    [InlineData("GET", "view/transfers", true, NativeApiForwardDecision.NotFound)]
    [InlineData("POST", "view/transfers/6f0c2a3e-0000-0000-0000-000000000000", true, NativeApiForwardDecision.NotFound)]
    [InlineData("GET", "view/transfers/notaguid", true, NativeApiForwardDecision.NotFound)]
    [InlineData("PUT", "view/transfers/6f0c2a3e-0000-0000-0000-000000000000/complete", true, NativeApiForwardDecision.NotFound)]
    // Nothing else under view/: other routes, trailing or extra segments, empty segments, odd IDs.
    [InlineData("GET", "view", true, NativeApiForwardDecision.NotFound)]
    [InlineData("GET", "view/", true, NativeApiForwardDecision.NotFound)]
    [InlineData("GET", "view/timeline/", true, NativeApiForwardDecision.NotFound)]
    [InlineData("GET", "view/timeline/x", true, NativeApiForwardDecision.NotFound)]
    [InlineData("GET", "view/uploads", true, NativeApiForwardDecision.NotFound)]
    [InlineData("GET", "view/profile", true, NativeApiForwardDecision.NotFound)]
    [InlineData("GET", "view/galleries/6f0c2a3e-0000-0000-0000-000000000000", true, NativeApiForwardDecision.NotFound)]
    [InlineData("GET", "view/galleries/notaguid/items", true, NativeApiForwardDecision.NotFound)]
    [InlineData("GET", "view/galleries/6f0c2a3e-0000-0000-0000-000000000000/items/x", true, NativeApiForwardDecision.NotFound)]
    [InlineData("GET", "view/items/6f0c2a3e-0000-0000-0000-000000000000/", true, NativeApiForwardDecision.NotFound)]
    [InlineData("GET", "view/items/notaguid", true, NativeApiForwardDecision.NotFound)]
    [InlineData("GET", "view/items/6f0c2a3e-0000-0000-0000-000000000000/original/x", true, NativeApiForwardDecision.NotFound)]
    [InlineData("GET", "view/items/6f0c2a3e-0000-0000-0000-000000000000/delete", true, NativeApiForwardDecision.NotFound)]
    [InlineData("GET", "view/items/6f0c2a3e000000000000000000000000", true, NativeApiForwardDecision.NotFound)]
    [InlineData("GET", "view/people//items", true, NativeApiForwardDecision.NotFound)]
    [InlineData("GET", "view/people/ana/items/x", true, NativeApiForwardDecision.NotFound)]
    [InlineData("GET", "view/people/a/b/items", true, NativeApiForwardDecision.NotFound)]
    [InlineData("GET", "view/people/items", true, NativeApiForwardDecision.NotFound)]
    [InlineData("GET", "view/places//items", true, NativeApiForwardDecision.NotFound)]
    [InlineData("GET", "view/places/paris/items/x", true, NativeApiForwardDecision.NotFound)]
    [InlineData("GET", "view/places/a/b/items", true, NativeApiForwardDecision.NotFound)]
    [InlineData("GET", "view/places/items", true, NativeApiForwardDecision.NotFound)]
    [InlineData("GET", "viewer/timeline", true, NativeApiForwardDecision.NotFound)]
    [InlineData("GET", "view/timelines", true, NativeApiForwardDecision.NotFound)]
    [InlineData("GET", "xview/timeline", true, NativeApiForwardDecision.NotFound)]
    [InlineData("GET", "api/view/timeline", true, NativeApiForwardDecision.NotFound)]
    // Climbing out of view/, encoded dots, backslashes and query or fragment characters in the path are refused.
    [InlineData("GET", "view/../health/ready", true, NativeApiForwardDecision.NotFound)]
    [InlineData("GET", "view/./timeline", true, NativeApiForwardDecision.NotFound)]
    [InlineData("GET", "view/timeline/../../settings", true, NativeApiForwardDecision.NotFound)]
    [InlineData("GET", "view/items/6f0c2a3e-0000-0000-0000-000000000000/../../../health", true, NativeApiForwardDecision.NotFound)]
    [InlineData("GET", "view/%2e%2e/health", true, NativeApiForwardDecision.NotFound)]
    [InlineData("GET", "view\timeline", true, NativeApiForwardDecision.NotFound)]
    [InlineData("GET", "view/timeline?scope=shared", true, NativeApiForwardDecision.NotFound)]
    [InlineData("GET", "view/timeline#x", true, NativeApiForwardDecision.NotFound)]
    [InlineData("GET", "view/people/a%2Fb/items", true, NativeApiForwardDecision.NotFound)]
    [InlineData("GET", "view/people/a?b/items", true, NativeApiForwardDecision.NotFound)]
    // Not part of the app surface.
    [InlineData("GET", "oauth/token", false, NativeApiForwardDecision.NotFound)]
    [InlineData("GET", "pairing/review/ABCD", true, NativeApiForwardDecision.NotFound)]
    [InlineData("POST", "pairing/decision", true, NativeApiForwardDecision.NotFound)]
    [InlineData("GET", "analytics/playback", true, NativeApiForwardDecision.NotFound)]
    [InlineData("GET", "playback/sessions", true, NativeApiForwardDecision.NotFound)]
    [InlineData("GET", "playback/history", true, NativeApiForwardDecision.NotFound)]
    [InlineData("GET", "settings/network", true, NativeApiForwardDecision.NotFound)]
    [InlineData("GET", "health/ready", true, NativeApiForwardDecision.NotFound)]
    [InlineData("GET", "", true, NativeApiForwardDecision.NotFound)]
    // Attempts to climb out of /api/v1 or smuggle other routes.
    [InlineData("GET", "display/../../health/ready", true, NativeApiForwardDecision.NotFound)]
    [InlineData("GET", "display/./home", true, NativeApiForwardDecision.NotFound)]
    [InlineData("GET", "display\\..\\settings", true, NativeApiForwardDecision.NotFound)]
    [InlineData("GET", "display/%2e%2e/health", true, NativeApiForwardDecision.NotFound)]
    [InlineData("GET", "display//home", true, NativeApiForwardDecision.NotFound)]
    [InlineData("GET", "displayx/home", true, NativeApiForwardDecision.NotFound)]
    public void Policy_AllowsOnlyThePairedDeviceSurface(string method, string path, bool bearer, NativeApiForwardDecision expected) =>
        Assert.Equal(expected, NativeApiForwardPolicy.Evaluate(method, path, bearer));

    [Fact]
    public async Task HomeOnlyTokens_WorkFromTheHomeNetwork_ButNeverWhenForwardedFromOutside()
    {
        var engineHits = 0;
        await using var engine = await TestApplication.StartEngineAsync(engineHits: () => Interlocked.Increment(ref engineHits));
        await using var dashboard = await TestApplication.StartDashboardAsync(engine.Address);
        using var client = new HttpClient { BaseAddress = dashboard.Address };

        using var home = Bearer(HttpMethod.Get, "/api/v1/display/home");
        home.Headers.Authorization = new AuthenticationHeaderValue("Bearer", "lan.token");
        using var homeResponse = await client.SendAsync(home);

        using var outside = Bearer(HttpMethod.Get, "/api/v1/display/home");
        outside.Headers.Authorization = new AuthenticationHeaderValue("Bearer", "lan.token");
        outside.Headers.Add("X-Forwarded-For", "203.0.113.9");
        using var outsideResponse = await client.SendAsync(outside);

        using var refresh = new HttpRequestMessage(HttpMethod.Post, "/api/v1/oauth/token")
        {
            Content = new FormUrlEncodedContent(new Dictionary<string, string> { ["grant_type"] = "refresh_token", ["refresh_token"] = "lan.refresh" }),
        };
        refresh.Headers.Add("X-Forwarded-For", "203.0.113.9");
        using var refreshResponse = await client.SendAsync(refresh);

        Assert.Equal(HttpStatusCode.OK, homeResponse.StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, outsideResponse.StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, refreshResponse.StatusCode);
        Assert.Equal(1, engineHits);
    }

    [Fact]
    public async Task AppDoor_IsOpenOnAFreshInstall_DiscoveryAnswersAndTheApiIsNotRefused()
    {
        var engineHits = 0;
        await using var engine = await TestApplication.StartEngineAsync(engineHits: () => Interlocked.Increment(ref engineHits));
        await using var dashboard = await TestApplication.StartDashboardAsync(engine.Address);
        using var client = new HttpClient { BaseAddress = dashboard.Address };
        using var request = Bearer(HttpMethod.Get, "/api/v1/display/home");

        using var discovery = await client.GetAsync("/.well-known/tuvima");
        using var api = await client.SendAsync(request);
        using var token = await client.PostAsync("/api/v1/oauth/token", null);

        Assert.Equal(HttpStatusCode.OK, discovery.StatusCode);
        var body = await discovery.Content.ReadFromJsonAsync<TuvimaDiscoveryResponse>();
        Assert.Equal($"{dashboard.Address.Scheme}://{dashboard.Address.Authority}/api/v1", body!.ApiBaseUrl);
        Assert.Equal($"{dashboard.Address.Scheme}://{dashboard.Address.Authority}/pair", body.VerificationUri);
        Assert.Equal(HttpStatusCode.OK, api.StatusCode);
        Assert.Equal(HttpStatusCode.OK, token.StatusCode);
        Assert.Equal(2, engineHits);
    }

    [Fact]
    public void NetworkSettingsGate_PicksUpAChangeWithoutRestart()
    {
        var dir = Path.Combine(Path.GetTempPath(), "tuvima-gate-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            var path = Path.Combine(dir, "network.json");
            var gate = new NetworkSettingsNativeAppAccessGate(new DashboardConfigurationReader(dir), dir);
            Assert.False(gate.AllowBrowserApps); // no file
            File.WriteAllText(path, "{\"native_app_access\":{\"allow_browser_apps\":true}}");
            Assert.True(gate.AllowBrowserApps);
            File.WriteAllText(path, "{\"native_app_access\":{\"allow_browser_apps\":false}}");
            File.SetLastWriteTimeUtc(path, DateTime.UtcNow.AddMinutes(1));
            Assert.False(gate.AllowBrowserApps);
        }
        finally
        {
            Directory.Delete(dir, recursive: true);
        }
    }

    [Fact]
    public async Task AppDoor_ForwardsOnlyAllowListedPathsAndNeverLeaksDashboardCredentials()
    {
        var seen = new List<(string Path, string? Authorization, string? Cookie, string? ServiceKey)>();
        await using var engine = await TestApplication.StartEngineAsync(record: context =>
        {
            lock (seen)
            {
                seen.Add((context.Request.Path, context.Request.Headers.Authorization, context.Request.Headers.Cookie,
                    context.Request.Headers["X-Tuvima-Service-Key"]));
            }
        });
        await using var dashboard = await TestApplication.StartDashboardAsync(engine.Address);
        using var client = new HttpClient { BaseAddress = dashboard.Address };

        using var allowed = Bearer(HttpMethod.Get, "/api/v1/display/home");
        allowed.Headers.TryAddWithoutValidation("Cookie", "dashboard-session=secret");
        allowed.Headers.TryAddWithoutValidation("X-Tuvima-Service-Key", "dashboard-service-key");
        using var allowedResponse = await client.SendAsync(allowed);

        using var unpaired = await client.GetAsync("/api/v1/display/home");
        using var admin = await client.SendAsync(Bearer(HttpMethod.Get, "/api/v1/analytics/playback"));
        using var traversal = await client.SendAsync(Bearer(HttpMethod.Get, "/api/v1/display/%2e%2e/%2e%2e/health/ready"));
        using var pairingStart = await client.PostAsync("/api/v1/oauth/device_authorization", new StringContent("{}"));

        Assert.Equal(HttpStatusCode.OK, allowedResponse.StatusCode);
        Assert.False(allowedResponse.Headers.Contains("Set-Cookie"));
        Assert.Equal(HttpStatusCode.Unauthorized, unpaired.StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, admin.StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, traversal.StatusCode);
        Assert.Equal(HttpStatusCode.OK, pairingStart.StatusCode);

        lock (seen)
        {
            Assert.Equal(["/api/v1/display/home", "/api/v1/oauth/device_authorization"], seen.Select(s => s.Path).ToArray());
            Assert.Equal("Bearer app-token", seen[0].Authorization);
            Assert.All(seen, s =>
            {
                Assert.True(string.IsNullOrEmpty(s.Cookie));
                Assert.True(string.IsNullOrEmpty(s.ServiceKey));
            });
        }
    }

    [Fact]
    public async Task PhotosDoor_ForwardsOnlyTheEleven_GetRoutesWithTheirQueryAndNeverAWrite()
    {
        var seen = new List<(string Method, string Path, string Query, string? Authorization)>();
        await using var engine = await TestApplication.StartEngineAsync(record: context =>
        {
            lock (seen)
            {
                seen.Add((context.Request.Method, context.Request.Path, context.Request.QueryString.Value ?? "", context.Request.Headers.Authorization));
            }
        });
        await using var dashboard = await TestApplication.StartDashboardAsync(engine.Address);
        using var client = new HttpClient { BaseAddress = dashboard.Address };

        using var timeline = await client.SendAsync(Bearer(HttpMethod.Get, "/api/v1/view/timeline?limit=50&cursor=abc"));
        using var original = await client.SendAsync(Bearer(HttpMethod.Get, "/api/v1/view/items/6f0c2a3e-0000-0000-0000-000000000000/original"));
        using var write = await client.SendAsync(Bearer(HttpMethod.Post, "/api/v1/view/timeline"));
        using var delete = await client.SendAsync(Bearer(HttpMethod.Delete, "/api/v1/view/items/6f0c2a3e-0000-0000-0000-000000000000"));
        using var other = await client.SendAsync(Bearer(HttpMethod.Get, "/api/v1/view/uploads"));
        using var traversal = await client.SendAsync(Bearer(HttpMethod.Get, "/api/v1/view/%2e%2e/%2e%2e/health/ready"));
        using var noToken = await client.GetAsync("/api/v1/view/timeline");

        Assert.Equal(HttpStatusCode.OK, timeline.StatusCode);
        Assert.Equal(HttpStatusCode.OK, original.StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, write.StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, delete.StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, other.StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, traversal.StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, noToken.StatusCode);
        lock (seen)
        {
            Assert.Equal(
                [("GET", "/api/v1/view/timeline", "?limit=50&cursor=abc"),
                 ("GET", "/api/v1/view/items/6f0c2a3e-0000-0000-0000-000000000000/original", "")],
                seen.Select(entry => (entry.Method, entry.Path, entry.Query)).ToArray());
            Assert.All(seen, entry => Assert.Equal("Bearer app-token", entry.Authorization));
        }
    }

    [Fact]
    public async Task DisplayAndDevicesDoor_NeverForwardsTheArtworkWorkspaceOrOtherDevicesRoutes()
    {
        var seen = new List<(string Method, string Path)>();
        await using var engine = await TestApplication.StartEngineAsync(record: context =>
        {
            lock (seen)
            {
                seen.Add((context.Request.Method, context.Request.Path));
            }
        });
        await using var dashboard = await TestApplication.StartDashboardAsync(engine.Address);
        using var client = new HttpClient { BaseAddress = dashboard.Address };
        const string id = "6f0c2a3e-0000-0000-0000-000000000000";

        using var browse = await client.SendAsync(Bearer(HttpMethod.Get, "/api/v1/display/browse?lane=watch"));
        using var selfRevoke = await client.SendAsync(Bearer(HttpMethod.Delete, $"/api/v1/devices/{id}"));
        using var artwork = await client.SendAsync(Bearer(HttpMethod.Get, "/api/v1/display/artwork?entityKind=media&search=a"));
        using var assets = await client.SendAsync(Bearer(HttpMethod.Get, "/api/v1/display/artwork/assets?search=a"));
        using var content = await client.SendAsync(Bearer(HttpMethod.Get, $"/api/v1/display/artwork/assets/{id}/content"));
        using var encoded = await client.SendAsync(Bearer(HttpMethod.Get, "/api/v1/display/home/%2e%2e/artwork/assets"));
        using var current = await client.SendAsync(Bearer(HttpMethod.Get, "/api/v1/devices/current"));
        using var backup = await client.SendAsync(Bearer(HttpMethod.Put, "/api/v1/devices/current/backup-profile"));

        Assert.Equal(HttpStatusCode.OK, browse.StatusCode);
        Assert.Equal(HttpStatusCode.OK, selfRevoke.StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, artwork.StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, assets.StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, content.StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, encoded.StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, current.StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, backup.StatusCode);
        lock (seen)
        {
            Assert.Equal(
                [("GET", "/api/v1/display/browse"), ("DELETE", $"/api/v1/devices/{id}")],
                seen.ToArray());
        }
    }

    [Theory]
    [InlineData("/application-events/%5C..%5C..%5Csystem%5Cstatus")]
    [InlineData("/application-events/..%5Chealth")]
    [InlineData("/application-events/%2e%2e/health")]
    [InlineData("/application-events/a//b")]
    public async Task EventsDoor_RefusesPathsThatEscapeTheHub(string path)
    {
        var engineHits = 0;
        await using var engine = await TestApplication.StartEngineAsync(engineHits: () => Interlocked.Increment(ref engineHits));
        await using var dashboard = await TestApplication.StartDashboardAsync(engine.Address);
        using var client = new HttpClient { BaseAddress = dashboard.Address };

        using var response = await client.SendAsync(Bearer(HttpMethod.Post, path));

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
        Assert.Equal(0, engineHits);
    }

    [Fact]
    public async Task EventsDoor_StillForwardsNormalNegotiation()
    {
        var seenPath = "";
        await using var engine = await TestApplication.StartEngineAsync(record: c => seenPath = c.Request.Path);
        await using var dashboard = await TestApplication.StartDashboardAsync(engine.Address);
        using var client = new HttpClient { BaseAddress = dashboard.Address };

        using var response = await client.SendAsync(Bearer(HttpMethod.Post, MediaEngine.Contracts.Authentication.ApplicationEventClientMethods.HubPath + "/negotiate"));

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(MediaEngine.Contracts.Authentication.ApplicationEventClientMethods.HubPath + "/negotiate", seenPath);
    }

    [Fact]
    public async Task PairingPage_IsNotHidden_OnAFreshInstall()
    {
        await using var engine = await TestApplication.StartEngineAsync();
        await using var dashboard = await TestApplication.StartDashboardAsync(engine.Address);
        using var client = new HttpClient { BaseAddress = dashboard.Address };

        using var response = await client.GetAsync("/pair?user_code=ABCD");

        Assert.NotEqual(HttpStatusCode.NotFound, response.StatusCode);
    }

    [Fact]
    public async Task PhoneBackup_ForwardsAFullBinaryChunkWithOffsetAndBearer()
    {
        var bytes = new byte[4 * 1024 * 1024];
        new Random(42).NextBytes(bytes);
        var path = $"/api/v1/view/transfers/{Guid.NewGuid():D}?offset=4290772992";
        await using var engine = await TestApplication.StartChunkReceiverAsync();
        await using var dashboard = await TestApplication.StartDashboardAsync(engine.Address);
        using var client = new HttpClient { BaseAddress = dashboard.Address };
        using var request = Bearer(HttpMethod.Put, path);
        request.Content = new ByteArrayContent(bytes);
        request.Content.Headers.ContentType = new MediaTypeHeaderValue("application/octet-stream");

        using var response = await client.SendAsync(request);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var received = await response.Content.ReadFromJsonAsync<string[]>();
        Assert.Equal([path, "Bearer app-token", "application/octet-stream", Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(bytes))], Assert.IsType<string[]>(received));
    }

    [Fact]
    public async Task ProxyClient_NeverReplaysEngineCookiesOrFollowsRedirects()
    {
        var cookies = new List<string>();
        var calls = 0;
        await using var engine = await TestApplication.StartEngineAsync(record: c =>
        {
            lock (cookies) { cookies.Add(c.Request.Headers.Cookie.ToString()); }
            if (Interlocked.Increment(ref calls) == 3)
            {
                c.Response.StatusCode = StatusCodes.Status302Found;
                c.Response.Headers.Location = "/health/ready";
            }
        });
        await using var dashboard = await TestApplication.StartDashboardAsync(engine.Address);
        using var client = new HttpClient(new HttpClientHandler { AllowAutoRedirect = false }) { BaseAddress = dashboard.Address };

        using var first = await client.SendAsync(Bearer(HttpMethod.Get, "/api/v1/display/home"));
        using var second = await client.SendAsync(Bearer(HttpMethod.Get, "/api/v1/display/home"));
        using var redirect = await client.SendAsync(Bearer(HttpMethod.Get, "/api/v1/display/home"));

        // The engine set a cookie on every reply; a second app must never have it sent back.
        Assert.All(cookies, cookie => Assert.True(string.IsNullOrEmpty(cookie)));
        Assert.Equal(HttpStatusCode.Redirect, redirect.StatusCode);
        Assert.Equal(3, calls);
    }

    [Fact]
    public async Task PairingActions_AreThrottledPerAppAddressAndInTotal()
    {
        var engineHits = 0;
        await using var engine = await TestApplication.StartEngineAsync(engineHits: () => Interlocked.Increment(ref engineHits));
        await using var dashboard = await TestApplication.StartDashboardAsync(engine.Address);
        using var client = new HttpClient { BaseAddress = dashboard.Address };

        var statuses = new List<HttpStatusCode>();
        for (var i = 0; i < NativeAppPairingThrottle.PerAddressPerMinute + 2; i++)
        {
            using var response = await client.PostAsync("/api/v1/oauth/device_authorization", new StringContent("{}"));
            statuses.Add(response.StatusCode);
            if (response.StatusCode == HttpStatusCode.TooManyRequests)
            {
                // Apps expect the OAuth error shape, not a bare status.
                var error = await response.Content.ReadFromJsonAsync<OAuthErrorResponse>();
                Assert.Equal("temporarily_unavailable", error!.Error);
                Assert.Equal(60, error.Interval);
            }
        }

        Assert.Equal(NativeAppPairingThrottle.PerAddressPerMinute, statuses.Count(s => s == HttpStatusCode.OK));
        Assert.Equal(2, statuses.Count(s => s == HttpStatusCode.TooManyRequests));
        Assert.Equal(NativeAppPairingThrottle.PerAddressPerMinute, engineHits);
    }

    [Fact]
    public async Task ApprovalPollingAndRefresh_AreLeftToTheEngine()
    {
        var engineHits = 0;
        await using var engine = await TestApplication.StartEngineAsync(engineHits: () => Interlocked.Increment(ref engineHits));
        await using var dashboard = await TestApplication.StartDashboardAsync(engine.Address);
        using var client = new HttpClient { BaseAddress = dashboard.Address };

        for (var i = 0; i < 30; i++)
        {
            using var response = await client.PostAsync("/api/v1/oauth/token", new StringContent("{}"));
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        }

        Assert.Equal(30, engineHits);
    }

    [Fact]
    public void Throttle_KeepsTheTotalBelowTheEnginesLimitAndRecoversAfterAMinute()
    {
        var clock = new ManualClock();
        var throttle = new NativeAppPairingThrottle(clock);

        var allowed = Enumerable.Range(0, 20).Count(i => throttle.TryAcquire($"10.0.0.{i}"));

        Assert.Equal(NativeAppPairingThrottle.TotalPerMinute, allowed);
        Assert.True(NativeAppPairingThrottle.TotalPerMinute < 10, "must leave room under the Engine's 10 per minute");
        clock.Advance(TimeSpan.FromSeconds(61));
        Assert.True(throttle.TryAcquire("10.0.0.99"));
    }

    [Fact]
    public async Task PairingPoll_PreservesTheEnginesSlowDownResponseAndRetryDeadline()
    {
        await using var engine = await TestApplication.StartThrottledEngineAsync();
        await using var dashboard = await TestApplication.StartDashboardAsync(engine.Address);
        using var client = new HttpClient { BaseAddress = dashboard.Address };
        using var response = await client.PostAsJsonAsync("/api/v1/oauth/token", new { client_id = "test" });

        Assert.Equal(HttpStatusCode.TooManyRequests, response.StatusCode);
        Assert.Equal(TimeSpan.FromSeconds(17), response.Headers.RetryAfter?.Delta);
        Assert.True(response.Headers.CacheControl?.NoStore);
        var error = Assert.IsType<OAuthErrorResponse>(await response.Content.ReadFromJsonAsync<OAuthErrorResponse>());
        Assert.Equal("slow_down", error.Error);
        Assert.Equal(17, error.Interval);
    }

    private sealed class ManualClock : TimeProvider
    {
        private DateTimeOffset now = new(2026, 10, 8, 12, 0, 0, TimeSpan.Zero);
        public override DateTimeOffset GetUtcNow() => now;
        public void Advance(TimeSpan by) => now += by;
    }

    private static HttpRequestMessage Bearer(HttpMethod method, string path)
    {
        var request = new HttpRequestMessage(method, path);
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", "app-token");
        return request;
    }

    private sealed class TestApplication(WebApplication app, Uri address) : IAsyncDisposable
    {
        public Uri Address { get; } = address;

        public static Task<TestApplication> StartEngineAsync(Action<HttpContext>? record = null, Action? engineHits = null) =>
            StartAsync(null, app => app.Run(context =>
            {
                engineHits?.Invoke();
                record?.Invoke(context);
                // A hostile Engine response must not be able to plant cookies on an app.
                context.Response.Headers.SetCookie = "engine=1";
                return Task.CompletedTask;
            }));

        public static Task<TestApplication> StartChunkReceiverAsync() =>
            StartAsync(null, app => app.Run(async context =>
            {
                var request = context.Request;
                var digest = await System.Security.Cryptography.SHA256.HashDataAsync(request.Body);
                await context.Response.WriteAsJsonAsync(new[]
                {
                    request.Path + request.QueryString, request.Headers.Authorization.ToString(), request.ContentType, Convert.ToHexString(digest),
                });
            }));

        public static Task<TestApplication> StartThrottledEngineAsync() =>
            StartAsync(null, app => app.Run(context =>
            {
                context.Response.StatusCode = StatusCodes.Status429TooManyRequests;
                context.Response.Headers.RetryAfter = "17";
                context.Response.Headers.CacheControl = "no-store";
                return context.Response.WriteAsJsonAsync(new OAuthErrorResponse { Error = "slow_down", Interval = 17 });
            }));

        public static Task<TestApplication> StartDashboardAsync(Uri engine) =>
            StartAsync(engine, app => app.MapClientApiEdge());

        private static async Task<TestApplication> StartAsync(Uri? engine, Action<WebApplication> configure)
        {
            var builder = WebApplication.CreateBuilder();
            builder.WebHost.UseUrls("http://127.0.0.1:0");
            builder.Services.AddAntiforgery();
            builder.Services.AddSingleton<NativeAppPairingThrottle>();
            builder.Services.AddSingleton(new MediaEngine.Web.Services.Configuration.IngressClassifier(null, []));

            builder.Services.AddClientApiProxyClient(engine!);
            builder.Services.AddHttpClient("EngineIdentity", client => client.BaseAddress = engine);
            var app = builder.Build();
            app.UseWebSockets();
            configure(app);
            await app.StartAsync();
            var addresses = app.Services.GetRequiredService<IServer>().Features.Get<IServerAddressesFeature>();
            return new(app, new Uri(addresses!.Addresses.Single()));
        }

        public async ValueTask DisposeAsync()
        {
            await app.StopAsync();
            await app.DisposeAsync();
        }
    }
}

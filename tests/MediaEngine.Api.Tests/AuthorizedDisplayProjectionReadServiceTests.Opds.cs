#if DEBUG
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Security.Claims;
using System.Text.Encodings.Web;
using System.Xml.Linq;
using Dapper;
using MediaEngine.Api.DevSupport;
using MediaEngine.Api.Endpoints;
using MediaEngine.Api.Security;
using MediaEngine.Api.Services.Reading;
using MediaEngine.Application.Display;
using MediaEngine.Application.Reading;
using MediaEngine.Contracts.Authentication;
using MediaEngine.Contracts.Reading;
using MediaEngine.Domain.Authorization;
using MediaEngine.Domain.Contracts;
using MediaEngine.Storage;
using MediaEngine.Storage.Contracts;
using MediaEngine.Storage.Reading;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace MediaEngine.Api.Tests;

public sealed partial class AuthorizedDisplayProjectionReadServiceTests
{
    private static readonly XNamespace Atom = "http://www.w3.org/2005/Atom";
    private const string Acquisition = "http://opds-spec.org/acquisition";

    [Fact]
    public async Task OfflineReading_RechecksAccessVersionAndNoteReplay()
    {
        var devices = new ClientAuthorizationService(
            new ClientAuthorizationRepository(_database), _accounts, _applications, new PermissionRegistry(), TimeProvider.System);
        var account = Guid.NewGuid();
        await CreateHumanAsync(account, EveryFeature, new HashSet<Guid>());
        var profile = ProfileOf(account);
        var started = await devices.BeginAsync(new DeviceAuthorizationRequest
        {
            ClientId = "tuvima-mobile",
            ClientName = "Fixture reader",
            ClientVersion = "1.0",
            DeviceName = "Fixture",
            DeviceClass = "mobile",
            Scope = "library.read progress.write downloads.read",
            Capabilities = new ClientCapabilitiesDto(),
        }, "https://library.example");
        Assert.True(await devices.DecideAsync(
            new PairingDecisionRequest { UserCode = started.UserCode, Approved = true, Scopes = ["library.read", "progress.write", "downloads.read"] },
            account, profile, profile));
        var token = Assert.IsType<OAuthTokenResponse>((await devices.ExchangeAsync(new OAuthTokenRequest
        {
            GrantType = ClientAuthorizationService.DeviceGrantType,
            ClientId = "tuvima-mobile",
            DeviceCode = started.DeviceCode,
        })).Success);
        await using var host = await StartOpdsAsync(null, devices);
        using var client = host.Client;
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token.AccessToken);
        var library = Guid.NewGuid();
        var asset = await AddPublicationAsync(host, library, "Offline");
        var path = Path.Combine(host.Files.FullName, asset.ToString("N") + ".epub");
        var bytes = await File.ReadAllBytesAsync(path);
        var hash = Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(bytes));
        using (var db = _database.CreateConnection())
        {
            db.Execute("UPDATE media_assets SET content_hash=@hash WHERE id=@asset", new { asset, hash });
        }

        var route = $"/api/v1/offline-reading/{asset:D}";
        var info = Assert.IsType<OfflinePublication>(await client.GetFromJsonAsync<OfflinePublication>(route));
        Assert.Equal("epub", info.Format);
        Assert.Equal(hash, info.Sha256);
        await File.WriteAllBytesAsync(path, new byte[bytes.Length]);
        Assert.Equal(HttpStatusCode.ServiceUnavailable, (await client.GetAsync(route)).StatusCode);
        File.Delete(path);
        Assert.Equal(HttpStatusCode.ServiceUnavailable, (await client.GetAsync(route)).StatusCode);
        await File.WriteAllBytesAsync(path, bytes);
        var file = route + "/file?hash=" + Uri.EscapeDataString(info.Hash);
        Assert.Equal(info.Bytes, (await client.GetByteArrayAsync(file)).LongLength);
        Assert.Equal(HttpStatusCode.NotFound, (await client.GetAsync(route + "/file?hash=old")).StatusCode);
        var note = new OfflineReadingNote(Guid.NewGuid(), info.Hash, "Private", Cfi: "epubcfi(/6/2!/4/2)");
        Assert.Equal(HttpStatusCode.Conflict, (await client.PostAsJsonAsync(route + "/notes", note with { Hash = "old" })).StatusCode);
        for (var i = 0; i < 2; i++)
        {
            Assert.Equal(HttpStatusCode.OK, (await client.PostAsJsonAsync(route + "/notes", note)).StatusCode);
        }

        using var connection = _database.CreateConnection();
        Assert.Equal(1, connection.ExecuteScalar<int>("SELECT COUNT(*) FROM notebook_annotations WHERE asset_id=@asset", new { asset }));
        await HideLibraryFromAsync(account, library);
        Assert.False((await client.GetAsync(route)).IsSuccessStatusCode);
        Assert.False((await client.GetAsync(file)).IsSuccessStatusCode);
        Assert.False((await client.PostAsJsonAsync(route + "/notes", note with { Id = Guid.NewGuid() })).IsSuccessStatusCode);
    }

    [Theory]
    [InlineData(PrincipalKind.ServiceApplication, true, HttpStatusCode.Forbidden)]
    [InlineData(PrincipalKind.DelegatedUserClient, false, HttpStatusCode.Forbidden)]
    [InlineData(PrincipalKind.DelegatedUserClient, true, HttpStatusCode.OK)]
    public async Task Opds_RequiresAProfileAndDelegatedConsent(PrincipalKind kind, bool consent, HttpStatusCode expected)
    {
        var account = Guid.NewGuid();
        await CreateHumanAsync(account, EveryFeature, new HashSet<Guid>());
        var application = new MediaEngine.Domain.Entities.Application
        {
            Id = Guid.NewGuid(),
            Name = "Fixture reader",
            ApplicationType = kind == PrincipalKind.ServiceApplication ? ApplicationType.ServerIntegration : ApplicationType.UserClient,
            IsEnabled = true,
            AuthorizationVersion = 1,
            CreatedAt = DateTimeOffset.UtcNow,
            UpdatedAt = DateTimeOffset.UtcNow,
        };
        await _applications.InsertApplicationAsync(application, new HashSet<ApplicationPermissionId> { ApplicationPermissionIds.LibraryRead });
        var identity = new ClaimsIdentity("test");
        identity.AddClaim(new Claim(TuvimaClaimTypes.PrincipalKind, kind.ToString()));
        identity.AddClaim(new Claim(TuvimaClaimTypes.ApplicationId, application.Id.ToString("D")));
        if (kind == PrincipalKind.DelegatedUserClient)
        {
            identity.AddClaim(new Claim(TuvimaClaimTypes.AccountId, account.ToString("D")));
            identity.AddClaim(new Claim(TuvimaClaimTypes.ActiveProfileId, ProfileOf(account).ToString("D")));
        }

        if (consent)
        {
            identity.AddClaim(new Claim(TuvimaClaimTypes.Scope, ApplicationPermissionIds.LibraryRead.Value));
        }

        await using var host = await StartOpdsAsync(new DefaultHttpContext { User = new ClaimsPrincipal(identity) });
        using var client = host.Client;
        var id = await AddPublicationAsync(host, Guid.NewGuid(), "Reader test");
        using var response = await client.GetAsync("/read/opds/");
        Assert.Equal(expected, response.StatusCode);
        if (expected == HttpStatusCode.OK)
        {
            var entry = Assert.Single(XElement.Parse(await response.Content.ReadAsStringAsync()).Elements(Atom + "entry"));
            var download = new Uri(response.RequestMessage!.RequestUri!, LinkTo(entry, Acquisition));
            Assert.Equal($"/read/{id:D}/file", download.AbsolutePath);
            Assert.Equal(HttpStatusCode.OK, (await client.GetAsync(download)).StatusCode);
        }
    }

    [Fact]
    public async Task Opds_PairedReadersCannotShareRestrictedLinksOrReuseRevokedAccess()
    {
        var devices = new ClientAuthorizationService(
            new ClientAuthorizationRepository(_database), _accounts, _applications, new PermissionRegistry(), TimeProvider.System);

        async Task<OAuthTokenResponse> PairAsync(Guid account, bool child)
        {
            await CreateHumanAsync(account, EveryFeature, new HashSet<Guid>());
            var profile = ProfileOf(account);
            if (child)
            {
                KidsLimitTestSupport.SetLimit(_database, profile, "PG", "PG", "PG", showUnrated: false);
            }

            var started = await devices.BeginAsync(new DeviceAuthorizationRequest
            {
                ClientId = "tuvima-mobile",
                ClientName = "Fixture reader",
                ClientVersion = "1.0",
                DeviceName = "Fixture",
                DeviceClass = "mobile",
                Scope = "library.read",
                Capabilities = new ClientCapabilitiesDto(),
            }, "https://library.example");
            Assert.True(await devices.DecideAsync(
                new PairingDecisionRequest { UserCode = started.UserCode, Approved = true, Scopes = ["library.read"] },
                account, profile, profile));
            return Assert.IsType<OAuthTokenResponse>((await devices.ExchangeAsync(new OAuthTokenRequest
            {
                GrantType = ClientAuthorizationService.DeviceGrantType,
                ClientId = "tuvima-mobile",
                DeviceCode = started.DeviceCode,
            })).Success);
        }

        var account = Guid.NewGuid();
        var adult = await PairAsync(account, child: false);
        var child = await PairAsync(Guid.NewGuid(), child: true);
        await using var host = await StartOpdsAsync(null, devices);
        using var client = host.Client;
        var root = new Uri(client.BaseAddress!, "/read/opds");
        var library = Guid.NewGuid();
        await AddPublicationAsync(host, library, "Restricted", rating: "R");
        // A stock reader's username/password fields must never accept a normal bearer or a household login.
        client.DefaultRequestHeaders.Authorization = Basic("tuvima", adult.AccessToken);
        Assert.Equal(HttpStatusCode.Unauthorized, (await client.GetAsync(root)).StatusCode);
        client.DefaultRequestHeaders.Authorization = Basic("household", "example");
        Assert.Equal(HttpStatusCode.Unauthorized, (await client.GetAsync(root)).StatusCode);
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", adult.AccessToken);
        var feed = await BrowseAsync(client, root);
        Assert.DoesNotContain(adult.AccessToken, feed.ToString());
        var file = new Uri(root, LinkTo(Assert.Single(feed.Elements(Atom + "entry")), Acquisition));
        client.DefaultRequestHeaders.Range = new RangeHeaderValue(0, 3);
        using var sample = await client.GetAsync(file);
        Assert.Equal(HttpStatusCode.PartialContent, sample.StatusCode);
        Assert.Equal("PK\x03\x04"u8.ToArray(), await sample.Content.ReadAsByteArrayAsync());

        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", child.AccessToken);
        Assert.Equal(HttpStatusCode.Forbidden, (await client.GetAsync(file)).StatusCode);
        client.DefaultRequestHeaders.Range = null;
        var childFeed = await BrowseAsync(client, root);
        Assert.Empty(childFeed.Elements(Atom + "entry"));
        Assert.NotEqual(feed.Element(Atom + "id")!.Value, childFeed.Element(Atom + "id")!.Value);

        Assert.True(await devices.RevokeDeviceAsync(adult.DeviceId, ProfileOf(account)));
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", adult.AccessToken);
        Assert.Equal(HttpStatusCode.Unauthorized, (await client.GetAsync(root)).StatusCode);
        client.DefaultRequestHeaders.Range = new RangeHeaderValue(0, 3);
        Assert.Equal(HttpStatusCode.Unauthorized, (await client.GetAsync(file)).StatusCode);
    }

    [Fact]
    public async Task Opds_ReaderPasswordIsReadOnlyScopedAndIndividuallyRevocable()
    {
        var devices = new ClientAuthorizationService(
            new ClientAuthorizationRepository(_database), _accounts, _applications, new PermissionRegistry(), TimeProvider.System);
        var account = Guid.NewGuid();
        await CreateHumanAsync(account, EveryFeature, new HashSet<Guid>());
        var profile = ProfileOf(account);
        var first = Assert.IsType<ReaderPairingResponse>(await devices.PairReaderAsync("Desk", account, profile, default));
        var second = Assert.IsType<ReaderPairingResponse>(await devices.PairReaderAsync("Travel", account, profile, default));
        Assert.NotEqual(first.Password, second.Password);
        Assert.Null(await devices.ValidateAccessTokenAsync(first.Password));
        Assert.Null(await devices.ValidateAccessTokenAsync("opds:" + first.Password));
        var device = await devices.GetDeviceAsync(first.DeviceId);
        Assert.Equal(ClientApiScopes.LibraryRead, device!.Scopes);

        await using var host = await StartOpdsAsync(null, devices);
        using var client = host.Client;
        var root = new Uri(client.BaseAddress!, "/read/opds");
        var library = Guid.NewGuid();
        var book = await AddPublicationAsync(host, library, "Dawn & Night");
        await AddPublicationAsync(host, library, "Midday");
        client.DefaultRequestHeaders.Authorization = Basic("tuvima", first.Password);
        using var probe = await client.SendAsync(new HttpRequestMessage(HttpMethod.Head, root));
        Assert.Equal(HttpStatusCode.OK, probe.StatusCode);
        Assert.Empty(await probe.Content.ReadAsByteArrayAsync());

        var catalog = await BrowseAsync(client, root);
        Assert.DoesNotContain(first.Password, catalog.ToString());
        var template = LinkTo(catalog, "search");
        Assert.Equal("opds?q={searchTerms}", template);
        var filtered = await BrowseAsync(client, new Uri(root, template.Replace("{searchTerms}", "DAWN%20%26")));
        var entry = Assert.Single(filtered.Elements(Atom + "entry"));
        var href = LinkTo(entry, Acquisition);
        Assert.Equal($"{book:D}/file.epub", href);
        var file = new Uri(root, href);
        using var head = await client.SendAsync(new HttpRequestMessage(HttpMethod.Head, file));
        Assert.Equal(HttpStatusCode.OK, head.StatusCode);
        Assert.True(head.Content.Headers.ContentLength > 4);
        Assert.Equal("application/epub+zip", head.Content.Headers.ContentType!.MediaType);
        Assert.Empty(await head.Content.ReadAsByteArrayAsync());
        var bytes = await client.GetByteArrayAsync(file);
        var digest = Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(bytes));
        using var unchanged = new HttpRequestMessage(HttpMethod.Get, file);
        unchanged.Headers.IfNoneMatch.ParseAdd($"\"{digest}\"");
        using var cached = await client.SendAsync(unchanged);
        Assert.Equal(HttpStatusCode.NotModified, cached.StatusCode);
        Assert.Equal($"\"{digest}\"", cached.Headers.ETag?.Tag);
        Assert.Empty(await cached.Content.ReadAsByteArrayAsync());
        using var stale = new HttpRequestMessage(HttpMethod.Get, file);
        stale.Headers.IfNoneMatch.ParseAdd($"\"{new string('0', 64)}\"");
        using var changed = await client.SendAsync(stale);
        Assert.Equal(bytes, await changed.Content.ReadAsByteArrayAsync());
        Assert.Equal(HttpStatusCode.NotFound, (await client.GetAsync($"/read/{book:D}/file.pdf")).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await client.GetAsync($"/read/{book:D}/metadata")).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await client.GetAsync($"/read/{book:D}/file")).StatusCode);

        client.DefaultRequestHeaders.Range = new RangeHeaderValue(0, 3);
        using var sample = await client.GetAsync(file);
        Assert.Equal(HttpStatusCode.PartialContent, sample.StatusCode);
        Assert.Equal("PK\x03\x04"u8.ToArray(), await sample.Content.ReadAsByteArrayAsync());
        Assert.True(await devices.RevokeDeviceAsync(first.DeviceId, profile));
        Assert.Equal(HttpStatusCode.Unauthorized, (await client.GetAsync(file)).StatusCode);
        client.DefaultRequestHeaders.Authorization = Basic("tuvima", second.Password);
        Assert.Equal(HttpStatusCode.PartialContent, (await client.GetAsync(file)).StatusCode);
        await HideLibraryFromAsync(account, library);
        // A household permission change invalidates existing device grants first.
        Assert.Equal(HttpStatusCode.Unauthorized, (await client.GetAsync(file)).StatusCode);
        var renewed = Assert.IsType<ReaderPairingResponse>(await devices.PairReaderAsync("Renewed", account, profile, default));
        client.DefaultRequestHeaders.Authorization = Basic("tuvima", renewed.Password);
        Assert.Equal(HttpStatusCode.Forbidden, (await client.GetAsync(file)).StatusCode);
    }

    [Fact]
    public async Task ReaderShelf_CombinesCurrentSelectionsAndRechecksTheProfileForEachRequest()
    {
        var devices = new ClientAuthorizationService(
            new ClientAuthorizationRepository(_database), _accounts, _applications, new PermissionRegistry(), TimeProvider.System);
        var account = Guid.NewGuid();
        await CreateHumanAsync(account, EveryFeature, new HashSet<Guid>());
        var profile = ProfileOf(account);
        var paired = Assert.IsType<ReaderPairingResponse>(await devices.PairReaderAsync("Desk", account, profile, default));
        var travel = Assert.IsType<ReaderPairingResponse>(await devices.PairReaderAsync("Travel", account, profile, default));
        var shelves = new ReaderShelfRepository(_database);
        var owner = new ReaderShelfOwner(paired.DeviceId, account, profile);
        var now = DateTimeOffset.UtcNow;
        var initial = Assert.IsType<ReaderPreferences>(shelves.Read(owner, now));
        Assert.False(initial.Progress);
        Assert.False(initial.Next);
        Assert.Null(initial.CatalogAt);
        Assert.Null(shelves.Read(owner with { Profile = Guid.NewGuid() }, now));
        Assert.False(await shelves.SetAsync(owner with { Account = Guid.NewGuid() }, new(null, null, true), null, now, default));

        await using var host = await StartOpdsAsync(null, devices);
        using var client = host.Client;
        var library = Guid.NewGuid();
        var a = await AddPublicationAsync(host, library, "First");
        var b = await AddPublicationAsync(host, library, "Second");
        await AddPublicationAsync(host, library, "Outside");
        var collection = Guid.NewGuid();
        using var conn = _database.CreateConnection();
        conn.Execute("""
            INSERT INTO collections(id,display_name,collection_type,membership_mode,resolution)
            VALUES(@collection,'Favorites','Custom','Manual','materialized');
            INSERT INTO collection_items(id,collection_id,work_id)
            SELECT randomblob(16),@collection,e.work_id FROM media_assets a JOIN editions e ON e.id=a.edition_id
            WHERE a.id IN (@a,@b);
            """, new { collection, a, b });
        var hash = conn.ExecuteScalar<string>("SELECT content_hash FROM media_assets WHERE id=@a", new { a });
        Assert.False(await shelves.SetAsync(owner, new(a, null, true), "stale", now, default));
        Assert.True(await shelves.SetAsync(owner, new(a, null, true), hash, now, default));
        Assert.True(await shelves.SetAsync(owner, new(a, null, true), hash, now, default));
        Assert.True(await shelves.SetAsync(owner, new(null, collection, true), null, now, default));
        Assert.Contains(collection, shelves.Read(owner, now)!.Collections);
        Assert.Equal(2, shelves.Memberships([collection], default)[collection].Count);
        var definition = Assert.Single(await new CollectionRepository(_database).GetMembershipDefinitionsAsync(),
            item => item.Id == collection);
        Assert.True(definition.IsEnabled);
        Assert.Equal("Custom", definition.CollectionType.ToString());
        Assert.Equal("Manual", definition.MembershipMode.ToString());
        Assert.Equal("Materialized", definition.Resolution.ToString());
        var url = new Uri(client.BaseAddress!, "/read/opds?shelf=selected");
        client.DefaultRequestHeaders.Authorization = Basic("tuvima", travel.Password);
        Assert.Empty((await BrowseAsync(client, url)).Elements(Atom + "entry"));
        client.DefaultRequestHeaders.Authorization = Basic("tuvima", paired.Password);
        var feed = await BrowseAsync(client, url);
        Assert.Equal(2, feed.Elements(Atom + "entry").Count());
        Assert.Equal("opds?shelf=selected&q={searchTerms}", LinkTo(feed, "search"));
        Assert.NotNull(shelves.Read(owner, now)!.CatalogAt);
        Assert.Null(shelves.Read(owner, now)!.ProgressAt);
        Assert.Equal(3, (await BrowseAsync(client, new Uri(client.BaseAddress!, "/read/opds"))).Elements(Atom + "entry").Count());
        conn.Execute("UPDATE collections SET is_enabled=0 WHERE id=@collection", new { collection });
        var remaining = Assert.Single((await BrowseAsync(client, url)).Elements(Atom + "entry"));
        Assert.Equal("First", remaining.Element(Atom + "title")!.Value);
        Assert.True(await devices.RevokeDeviceAsync(paired.DeviceId, profile));
        Assert.Null(shelves.Read(owner, now));
        Assert.Equal(HttpStatusCode.Unauthorized, (await client.GetAsync(url)).StatusCode);
        client.DefaultRequestHeaders.Authorization = Basic("tuvima", travel.Password);
        Assert.Empty((await BrowseAsync(client, url)).Elements(Atom + "entry"));
        await HideLibraryFromAsync(account, library);
        Assert.Equal(HttpStatusCode.Unauthorized, (await client.GetAsync(url)).StatusCode);
    }

    [Fact]
    public void ReaderShelf_NumberedRunSkipsExtrasAndDoesNotGuessBetweenTiedVolumes()
    {
        var first = new ReaderNextIssueMember { WorkId = Guid.NewGuid(), WorkOrdinalSort = 1 };
        var next = new ReaderNextIssueMember { WorkId = Guid.NewGuid(), WorkOrdinalSort = 3 };
        var extra = new ReaderNextIssueMember
        {
            WorkId = Guid.NewGuid(),
            WorkOrdinalSort = 2,
            MembershipScope = MediaEngine.Domain.Constants.SeriesMembershipScopeNames.Supplementary,
        };
        var tied = new ReaderNextIssueMember { WorkId = Guid.NewGuid(), WorkOrdinalSort = 3 };
        Assert.Null(ReaderShelfAccess.NextOwned([first, next], _ => false));
        Assert.Equal(next.WorkId, ReaderShelfAccess.NextOwned([next, first, extra], id => id == first.WorkId));
        Assert.Null(ReaderShelfAccess.NextOwned([first, next, tied], id => id == first.WorkId));
        Assert.Null(ReaderShelfAccess.NextOwned([first, next], _ => true));
    }

    [Fact]
    public async Task Opds_OnlyAnActiveProfileCanBrowse_AndLinksConveyNoGrant()
    {
        var account = Guid.NewGuid();
        var library = Guid.NewGuid();
        await CreateHumanAsync(account, EveryFeature, new HashSet<Guid>());
        await using var host = await StartOpdsAsync(HumanContext(account, ProfileOf(account)));
        using var client = host.Client;
        var book = await AddPublicationAsync(host, library, "My book");
        using var anonymous = new HttpClient { BaseAddress = client.BaseAddress };
        Assert.Equal(HttpStatusCode.Unauthorized, (await anonymous.GetAsync("/read/opds")).StatusCode);
        Assert.Equal(HttpStatusCode.MethodNotAllowed, (await client.PostAsync("/read/opds", null)).StatusCode);
        foreach (var invalid in new[] { "?after=bad", "?after=", $"?after={book}&after={book}", $"?profileId={Guid.NewGuid()}",
            "?q=test&q=again", "?q=test%00query", "?q=" + new string('x', 121) })
        {
            Assert.Equal(HttpStatusCode.BadRequest, (await client.GetAsync("/read/opds" + invalid)).StatusCode);
        }

        var page = await BrowseAsync(client, new Uri(client.BaseAddress!, "/read/opds"));
        var entry = Assert.Single(page.Elements(Atom + "entry"));
        var href = LinkTo(entry, Acquisition);
        Assert.Equal($"{book:D}/file", href);
        Assert.Equal(HttpStatusCode.Unauthorized, (await anonymous.GetAsync("/read/" + href)).StatusCode);

        // The same URL stops working immediately on a change to the household ceiling.
        await HideLibraryFromAsync(account, library);
        Assert.Equal(HttpStatusCode.Forbidden, (await client.GetAsync("/read/" + href)).StatusCode);
        Assert.Empty((await BrowseAsync(client, new Uri(client.BaseAddress!, "/read/opds"))).Elements(Atom + "entry"));
    }

    [Fact]
    public async Task Opds_PagesTheEligibleFilesOnly_AndDownloadsEachAdvertisedType()
    {
        var (account, profile, library, _) = await SeedKidsCatalogueAsync();
        var hidden = Guid.NewGuid();
        await HideLibraryFromAsync(account, hidden);
        KidsLimitTestSupport.SetLimit(_database, "PG");
        await using var host = await StartOpdsAsync(HumanContext(account, profile));
        using var client = host.Client;
        var expected = new Dictionary<Guid, byte[]>();
        for (var i = 0; i < 21; i++)
        {
            var (ext, bytes) = i switch
            {
                0 => (".cbz", CbzBuilder.Create("A comic")),
                1 => (".pdf", DocumentFixtures.Pdf("Example")),
                _ => (".epub", EpubBuilder.Create($"Story {i}", "Example", "0000000000000", 2026, "Sample")),
            };
            var id = await AddPublicationAsync(host, library, $"Story {i}\u0001 & <test> 📚", ext, bytes);
            expected.Add(id, bytes);
        }

        await AddPublicationAsync(host, library, "Blocked rating", rating: "R");
        await AddPublicationAsync(host, library, "Unrated", rating: null);
        await AddPublicationAsync(host, hidden, "Hidden library");
        await AddPublicationAsync(host, library, "Unsupported", ".mobi");
        await AddPublicationAsync(host, library, "Missing", missing: true);
        await AddPublicationAsync(host, library, "Other lane", mediaType: "Movie");

        var root = new Uri(client.BaseAddress!, "/read/opds");
        if (Environment.GetEnvironmentVariable("TUVIMA_TEST_OPDS_PROBE") == "1")
        {
            // Optional second implementation of the client, run only against this disposable fixture.
            var script = Path.Combine(FindOpdsRoot(), "tools", "Test-OpdsCatalog.py");
            var start = new System.Diagnostics.ProcessStartInfo("python3")
            {
                ArgumentList = { script, root.Port.ToString(System.Globalization.CultureInfo.InvariantCulture) },
                RedirectStandardInput = true,
                RedirectStandardOutput = true,
                UseShellExecute = false,
            };
            using var probe = System.Diagnostics.Process.Start(start)!;
            await probe.StandardInput.WriteLineAsync(client.DefaultRequestHeaders.Authorization!.Parameter);
            probe.StandardInput.Close();
            var report = await probe.StandardOutput.ReadToEndAsync();
            await probe.WaitForExitAsync();
            Assert.Equal(0, probe.ExitCode);
            Assert.Contains("21 entries on 2 page(s)", report);
        }

        var search = new Uri(root, "?q=%26%20%3Ctest%3E");
        var matching = await BrowseAsync(client, search);
        var nextMatch = new Uri(search, LinkTo(matching, "next"));
        Assert.Contains("q=%26%20%3Ctest%3E&after=", nextMatch.Query);
        Assert.Single((await BrowseAsync(client, nextMatch)).Elements(Atom + "entry"));

        var first = await BrowseAsync(client, root);
        var next = new Uri(root, LinkTo(first, "next"));
        Assert.Equal(20, first.Elements(Atom + "entry").Count());
        Assert.Equal(next, new Uri(root, LinkTo(await BrowseAsync(client, root), "next")));
        var second = await BrowseAsync(client, next);
        Assert.Equal(first.Element(Atom + "id")!.Value, second.Element(Atom + "id")!.Value);
        Assert.Single(second.Elements(Atom + "entry"));
        Assert.Equal(root, new Uri(next, LinkTo(second, "start")));
        Assert.DoesNotContain(second.Elements(Atom + "link"), link => (string?)link.Attribute("rel") == "next");
        foreach (var entry in first.Elements(Atom + "entry").Concat(second.Elements(Atom + "entry")))
        {
            Assert.EndsWith("\uFFFD & <test> 📚", entry.Element(Atom + "title")!.Value);
            var id = Guid.Parse(entry.Element(Atom + "id")!.Value["urn:uuid:".Length..]);
            Assert.True(expected.Remove(id, out var bytes));
            var link = Assert.Single(entry.Elements(Atom + "link"), link => (string?)link.Attribute("rel") == Acquisition);
            Assert.Equal($"{id:D}/file", link.Attribute("href")!.Value);
            using var download = await client.GetAsync(new Uri(root, link.Attribute("href")!.Value));
            Assert.Equal(HttpStatusCode.OK, download.StatusCode);
            Assert.Equal(link.Attribute("type")!.Value, download.Content.Headers.ContentType!.MediaType);
            Assert.Equal(bytes, await download.Content.ReadAsByteArrayAsync());
            using var request = new HttpRequestMessage(HttpMethod.Get, download.RequestMessage!.RequestUri);
            request.Headers.Range = new RangeHeaderValue(1, 4);
            using var part = await client.SendAsync(request);
            Assert.Equal(HttpStatusCode.PartialContent, part.StatusCode);
            Assert.Equal(new ContentRangeHeaderValue(1, 4, bytes.Length), part.Content.Headers.ContentRange);
            Assert.Equal(bytes[1..5], await part.Content.ReadAsByteArrayAsync());
        }

        Assert.Empty(expected);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Opds_EvenUnlockedVaultBooksAndMixedWorksStayOut(bool unlocked)
    {
        var shape = await SeedVaultAsync(false, false);
        var session = NewVaultSession(shape.Account);
        if (unlocked)
        {
            await UnlockVaultAsync(session);
        }

        await using var host = await StartOpdsAsync(VaultContext(shape.Account, session));
        using var client = host.Client;
        await AddPublicationAsync(host, shape.NormalLibrary, "Shared");
        await AddPublicationAsync(host, shape.VaultLibrary, "Vault only");
        var mixed = await AddPublicationAsync(host, shape.NormalLibrary, "Mixed");
        using var connection = _database.CreateConnection();
        var work = connection.ExecuteScalar<Guid>("SELECT work_id FROM editions WHERE id=(SELECT edition_id FROM media_assets WHERE id=@mixed)", new { mixed });
        await InsertAssetForWorkAsync(work, Guid.NewGuid(), shape.VaultLibrary, "Other copy", createWork: false);
        var page = await BrowseAsync(client, new Uri(client.BaseAddress!, "/read/opds"));
        Assert.Equal("Shared", Assert.Single(page.Elements(Atom + "entry")).Element(Atom + "title")!.Value);
        Assert.DoesNotContain("Vault only", page.ToString());
        Assert.DoesNotContain("Mixed", page.ToString());
        Assert.Equal(HttpStatusCode.NotFound, (await client.GetAsync($"/read/{mixed:D}/file.epub")).StatusCode);
    }

    private static AuthenticationHeaderValue Basic(string user, string password) =>
        new("Basic", Convert.ToBase64String(System.Text.Encoding.UTF8.GetBytes(user + ":" + password)));

    private static string FindOpdsRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "MediaEngine.slnx")))
        {
            dir = dir.Parent;
        }

        return dir?.FullName ?? throw new InvalidOperationException("Cannot locate the repository root.");
    }

    private static string LinkTo(XElement element, string rel) =>
        Assert.Single(element.Elements(Atom + "link"), link => (string?)link.Attribute("rel") == rel).Attribute("href")!.Value;

    private static async Task<XElement> BrowseAsync(HttpClient client, Uri address)
    {
        using var response = await client.GetAsync(address);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.True(response.Headers.CacheControl is { Private: true, NoStore: true });
        Assert.Equal("application/atom+xml", response.Content.Headers.ContentType!.MediaType);
        Assert.Contains("profile=opds-catalog", response.Content.Headers.ContentType.ToString());
        Assert.Contains("kind=acquisition", response.Content.Headers.ContentType.ToString());
        var feed = XElement.Parse(await response.Content.ReadAsStringAsync());
        Assert.Equal(Atom + "feed", feed.Name);
        Assert.Equal(address, new Uri(address, LinkTo(feed, "self")));
        return feed;
    }

    private async Task<Guid> AddPublicationAsync(OpdsHost host, Guid library, string title, string extension = ".epub",
        byte[]? bytes = null, string? rating = "G", bool missing = false, string mediaType = "Book")
    {
        var (work, asset) = await InsertOwnedWorkWithIdAsync(library, title, extension == ".cbz" ? "Comic" : mediaType);
        var path = Path.Combine(host.Files.FullName, asset.ToString("N") + extension);
        if (!missing)
        {
            await File.WriteAllBytesAsync(path, bytes ?? EpubBuilder.Create("Book", "Example", "0000000000000", 2026, "Sample"));
        }

        using var connection = _database.CreateConnection();
        connection.Execute("UPDATE media_assets SET file_path_root=@path WHERE id=@asset", new { asset, path });
        if (rating is not null)
        {
            connection.Execute("INSERT INTO canonical_values(entity_id,key,value,last_scored_at) VALUES(@work,'content_rating',@rating,CURRENT_TIMESTAMP)", new { work, rating });
        }

        return asset;
    }

    // Kestrel on an ephemeral loopback port. Paired readers use the production bearer handler. Both GETs use the real
    // authority resolver, viewer projection, asset filters and file response against the same temporary store.
    private async Task<OpdsHost> StartOpdsAsync(DefaultHttpContext? person, ClientAuthorizationService? devices = null)
    {
        var builder = WebApplication.CreateBuilder();
        builder.WebHost.UseUrls("http://127.0.0.1:0");
        var services = builder.Services;
        var token = Guid.NewGuid().ToString("N");
        if (devices is not null)
        {
            services.AddScoped(_ => new TuvimaIdMemberRule(new AccountExternalLoginRepository(_database), new IdentityRepository(_database)));
            services.AddSingleton<MediaEngine.Identity.Contracts.IFirstPartyIdentityService>(_ => null!);
            services.AddSingleton(devices);
            services.AddAuthentication(TuvimaAuthDefaults.Scheme)
                .AddScheme<AuthenticationSchemeOptions, TuvimaAuthenticationHandler>(TuvimaAuthDefaults.Scheme, _ => { });
        }
        else
        {
            services.AddSingleton(new OpdsLogin(token, person!.User));
            services.AddAuthentication("test").AddScheme<AuthenticationSchemeOptions, OpdsAuthentication>("test", _ => { });
        }

        services.AddAuthorization(options => options.AddPolicy(AuthPolicies.Authenticated, policy => policy.RequireAuthenticatedUser()));
        services.AddHttpContextAccessor();
        services.AddSingleton<IDatabaseConnection>(_database);
        services.AddSingleton<IRequestAuthorityResolver>(Authorities());
        services.AddSingleton<IProfileAccessRepository>(new ProfileAccessRepository(_database));
        services.AddSingleton(SelectedAwareRule());
        services.AddSingleton<IGrantAdminUnlockService>(new GrantAdminUnlockService(new ProfileAccessRepository(_database), new StubProfilePins(), TimeProvider.System));
        services.AddScoped<IAccountAccessDecisionService, AccountAccessDecisionService>();
        services.AddSingleton<IApplicationRepository>(_applications);
        services.AddSingleton<IPermissionRegistry, PermissionRegistry>();
        services.AddSingleton<IAuthorizationAuditWriter>(new AuthorizationAuditWriter(_accounts));
        services.AddScoped<IAuthorizationEvaluator, AuthorizationEvaluator>();
        services.AddScoped<CatalogueResourceAuthorizationService>();
        services.AddSingleton<IRawDisplayProjectionReadService>(RealReaders());
        services.AddScoped<IDisplayProjectionReadService, AuthorizedDisplayProjectionReadService>();
        services.AddScoped<IViewerAccessService, ViewerAccessService>();
        services.AddSingleton<IMediaAssetRepository, MediaAssetRepository>();
        services.AddSingleton<ICollectionRepository, CollectionRepository>();
        services.AddSingleton<IProfileRepository, ProfileRepository>();
        services.AddSingleton(TimeProvider.System);
        services.AddSingleton<ReaderDeliveryRepository>();
        services.AddSingleton<ReaderShelfRepository>();
        services.AddSingleton<ICanonicalValueRepository, CanonicalValueRepository>();
        services.AddSingleton<MediaEditorEditionArtworkRepository>();
        services.AddHttpClient();
        services.AddSingleton(new MediaEngine.Domain.Services.AssetPathService(Path.GetDirectoryName(_databasePath)!));
        services.AddSingleton<MediaEngine.Application.Artwork.ArtworkAssetService>();
        services.AddScoped<ReaderShelfAccess>();
        services.AddSingleton<NotebookRepository>();
        services.AddSingleton<NotebookService>();
        services.AddSingleton<IConfigurationLoader>(new LibrariesOnlyBrowseLoader());
        services.AddSingleton<IUserStateStore, UserStateRepository>();
        // Other /read handlers are mapped but must not be called.
        services.AddSingleton<IEpubContentService>(_ => throw new InvalidOperationException());
        services.AddSingleton<IReaderTitleService>(_ => throw new InvalidOperationException());
        services.AddSingleton<IReaderNextIssueService>(_ => throw new InvalidOperationException());
        services.AddSingleton<IComicPageService>(_ => new ComicPageService(() => new()));
        var app = builder.Build();
        app.UseAuthentication();
        app.UseAuthorization();
        app.MapReadEndpoints();
        app.MapOpdsEndpoints();
        app.MapOfflineReading();
        await app.StartAsync();
        return new OpdsHost(app, token);
    }

    private sealed record OpdsLogin(string Token, ClaimsPrincipal User);

    private sealed class OpdsAuthentication(IOptionsMonitor<AuthenticationSchemeOptions> options,
        ILoggerFactory logger, UrlEncoder encoder, OpdsLogin login)
        : AuthenticationHandler<AuthenticationSchemeOptions>(options, logger, encoder)
    {
        protected override Task<AuthenticateResult> HandleAuthenticateAsync() => Task.FromResult(
            Request.Headers.Authorization == $"Bearer {login.Token}"
                ? AuthenticateResult.Success(new AuthenticationTicket(login.User, Scheme.Name))
                : AuthenticateResult.NoResult());
    }

    private sealed class OpdsHost(WebApplication app, string token) : IAsyncDisposable
    {
        public DirectoryInfo Files { get; } = Directory.CreateTempSubdirectory("tuvima_opds_");
        public HttpClient Client { get; } = new()
        {
            BaseAddress = new Uri(app.Urls.Single()),
            DefaultRequestHeaders = { Authorization = new AuthenticationHeaderValue("Bearer", token) },
        };

        public async ValueTask DisposeAsync()
        {
            await app.StopAsync();
            await app.DisposeAsync();
            Files.Delete(recursive: true);
        }
    }
}
#endif

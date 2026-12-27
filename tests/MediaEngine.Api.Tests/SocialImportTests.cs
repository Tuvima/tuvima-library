using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Dapper;
using MediaEngine.Application.Enrichment.WorldDrafts;
using MediaEngine.Contracts.Details;
using MediaEngine.Domain.Models;
using MediaEngine.Storage;
using MediaEngine.TestSupport;
using Microsoft.Extensions.Configuration;

namespace MediaEngine.Api.Tests;

public sealed class SocialImportTests
{
    private static byte[] Fixture(string name)
    {
        using var input = typeof(SocialImportTests).Assembly.GetManifestResourceStream($"Canterbury.{name}")!;
        using var buffer = new MemoryStream();
        input.CopyTo(buffer);
        return buffer.ToArray();
    }

    private static byte[] Release(int revision) => Fixture($"{revision}.json");
    private static IConfigurationRoot Trust()
    {
        var config = new ConfigurationBuilder().AddInMemoryCollection().Build();
        config["WorldImports:PublicKeys:fixture"] = Encoding.UTF8.GetString(Fixture("key.txt"));
        return config;
    }

    [Fact]
    public void SignedSocialBytesRequirePinnedKeyAndCurrentEvidence()
    {
        var config = Trust();
        var bytes = Release(3);
        var now = DateTimeOffset.UtcNow;
        Assert.Null(SocialPackage.Verify(bytes, null, now, out _, out var error));
        Assert.Equal("Unknown", error);
        Assert.Null(SocialPackage.Verify(bytes, config, now.AddYears(100), out _, out _));
        var json = Encoding.UTF8.GetString(bytes);
        foreach (var bad in new[] { json.Replace("Holden", "H0lden", StringComparison.Ordinal),
            "{\"artwork\":null," + json[1..], "{\"algorithm\":\"ES256\"," + json[1..], "null", "{}" })
        {
            Assert.Null(SocialPackage.Verify(Encoding.UTF8.GetBytes(bad), config, now, out _, out _));
        }
        var package = SocialPackage.Verify(bytes, config, now, out _, out _);
        Assert.Equal(2, package!.Entries.Length);
        Assert.Equal("reader", package.Entries.Single(x => x.Kind == "bookmark").Credit);
        var payload = JsonDocument.Parse(json).RootElement.GetProperty("payload").GetString()!;
        using var signing = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        config["WorldImports:PublicKeys:fixture"] = Convert.ToBase64String(signing.ExportSubjectPublicKeyInfo());
        Assert.Null(SocialPackage.Verify(bytes, config, now, out _, out _));
        foreach (var changed in new[] { payload.Replace("\"schema\":1", "\"schema\":2", StringComparison.Ordinal),
            "{\"artwork\":\"https://example.invalid\"," + payload[1..],
            payload.Replace("\"novels\"", "null", StringComparison.Ordinal) })
        {
            var data = Encoding.UTF8.GetBytes(changed);
            var signed = JsonSerializer.SerializeToUtf8Bytes(new
            {
                algorithm = "ES256",
                keyId = "fixture",
                payload = changed,
                size = data.Length,
                digest = Convert.ToHexString(SHA256.HashData(data)),
                signature = signing.SignData(data, HashAlgorithmName.SHA256)
            });
            Assert.Null(SocialPackage.Verify(signed, config, now, out _, out _));
        }
        config["WorldImports:PublicKeys:fixture"] = "bad";
        Assert.Null(SocialPackage.Verify(bytes, config, now, out _, out _));
    }

    [Theory]
    [InlineData("Books", "edition")]
    [InlineData("Audiobooks", "audio")]
    public async Task CanterburyOfflineFromSocialToCompanion(string media, string editionName)
    {
        DapperConfiguration.Configure();
        var path = Path.Combine(Path.GetTempPath(), $"social-import-{Guid.NewGuid():N}.db");
        try
        {
            using var database = new DatabaseConnection(path);
            database.InitializeSchema();
            using var sql = database.CreateConnection();
            var owner = Guid.NewGuid();
            var asset = Guid.NewGuid();
            var work = Guid.NewGuid();
            sql.Execute("""
                INSERT INTO profiles(id,display_name,created_at) VALUES(@owner,'Owner',datetime('now'));
                INSERT INTO works(id,media_type,wikidata_match_locked) VALUES(@work,@media,1);
                INSERT INTO editions(id,work_id) VALUES(@edition,@work);
                INSERT INTO media_assets(id,edition_id,library_id,content_hash,file_path_root)
                    VALUES(@asset,@edition,@library,'original','synthetic');
                INSERT INTO audiobook_bookmarks(id,profile_id,work_id,asset_id,position_seconds,label,note,created_at,is_global)
                    VALUES(@personal,@owner,@work,@asset,30,'Private label','Private note',datetime('now'),0);
                """, new { owner, work, media, asset, library = Guid.NewGuid().ToString(), edition = Guid.NewGuid(), personal = Guid.NewGuid() });
            var config = Trust();
            var service = new PrivateWorldService(database, config);
            Task<Guid?> Owner() => Task.FromResult<Guid?>(owner);
            Task<bool> Allow() => Task.FromResult(true);
            var view = await service.ExecuteAsync(work, null, Owner, _ => Allow(), default);
            var version = view!.Version;
            Task<PrivateWorld?> Send(WorldImport request) =>
                service.TransferAsync(asset, new(version, Package: request), Owner, default);
            async Task<LensView> Lens(SpoilerLevel level = SpoilerLevel.Strict) =>
                (await new PrivateWorldService(database, config).LensAsync(asset, new(owner, Seconds: 30),
                    Allow, () => Task.FromResult(level), default))!;
            async Task<WorldImport> Preview(int revision)
            {
                var request = new WorldImport(Release(revision));
                var review = (await Send(request))!.Review!;
                request = request with { Match = review.Matches.Single(x => x.Edition == editionName).Id };
                review = (await Send(request))!.Review!;
                Assert.NotNull(review.Confirmation);
                return request with { Confirm = review.Confirmation };
            }
            async Task Apply(WorldImport request) => Assert.True((await Send(request))?.Review?.Unchanged);
            async Task Undo()
            {
                var rollback = new WorldImport(null, Rollback: true);
                await Apply(rollback with { Confirm = (await Send(rollback))!.Review!.Confirmation });
            }

            sql.Execute("UPDATE works SET media_type='TV'");
            var tv = await service.ExecuteAsync(asset, null, Owner, _ => Allow(), default);
            var mismatch = await service.TransferAsync(asset, new(tv!.Version, Package: new(Release(3))), Owner, default);
            Assert.Equal("Mismatch", mismatch!.Error);
            sql.Execute("UPDATE works SET media_type=@media", new { media });
            var first = await Preview(1);
            var stale = await Preview(3);
            Assert.Empty((await Lens()).Links);
            Assert.Null(await service.TransferAsync(asset, new(version, Package: first), () => Task.FromResult<Guid?>(null), default));
            var mixed = new WorldTransfer(version, Article: new(Guid.NewGuid(), "Private text", "", "Local", true, null), Package: first);
            Assert.Null(await service.TransferAsync(asset, mixed, Owner, default));
            await Apply(first);
            Assert.Null(await Send(stale));
            Assert.Equal("captain", (await Lens()).Links.First().Role);
            var correction = await Preview(3);
            await Apply(correction);
            var receipt = sql.ExecuteScalar<string>("SELECT version FROM private_world_drafts");
            await Apply(correction);
            Assert.Equal(receipt, sql.ExecuteScalar<string>("SELECT version FROM private_world_drafts"));
            var result = await Lens();
            Assert.Equal("executive_officer", Assert.Single(result.Links, x => x.Forward).Role);
            Assert.Contains(result.Marks!, x => x.Category == "World" && x.Personal == null &&
                x.Label.Contains("chapter one · Check the crew list here · reader", StringComparison.Ordinal));
            Assert.Contains(result.Marks!, x => x.Category == "Personal");
            var shelf = await service.BrowseAsync(null, owner, _ => Allow(), SpoilerLevel.Strict, default);
            Assert.Equal(asset, Assert.Single(shelf!.Sources!).Asset);
            Assert.Empty((await service.BrowseAsync(null, Guid.NewGuid(), _ => Allow(), SpoilerLevel.Strict, default))!.Sources!);
            Assert.Equal("Older", (await Send(first))!.Error);
            await Undo();
            Assert.Empty((await Lens()).Links);
            await Apply(await Preview(3));

            var saved = await service.ExecuteAsync(asset, new(version, Guid.NewGuid(), Name: "Holden",
                Vessel: "Canterbury", Type: "spacecraft", Role: "pilot", Reference: "Local",
                Confirmed: true, Introduction: true), Owner, _ => Allow(), default);
            version = saved!.Version;
            Assert.Equal("pilot", Assert.Single((await Lens()).Links, x => x.Forward).Role);
            await Apply(await Preview(4));
            await Undo();
            Assert.DoesNotContain((await Lens()).Marks!, x => x.Category == "World");
            await Apply(await Preview(5));
            Assert.Equal("pilot", (await Lens()).Links.First().Role);
            await Apply(await Preview(6));
            Assert.DoesNotContain((await Lens()).Marks!, x => x.Category == "World");
            Assert.Contains((await Lens(SpoilerLevel.Everything)).Marks!, x => x.Category == "World");
            config["WorldImports:PublicKeys:fixture"] = null;
            Assert.DoesNotContain((await Lens(SpoilerLevel.Everything)).Marks!, x => x.Category == "World");
            Assert.Equal("Private note", sql.ExecuteScalar<string>("SELECT note FROM audiobook_bookmarks"));
            Assert.Equal(0, sql.ExecuteScalar<int>("SELECT count(*) FROM user_states"));
        }
        finally
        {
            TestTemp.ReleaseSqlitePool(path);
            foreach (var suffix in new[] { "", "-wal", "-shm" })
            {
                File.Delete(path + suffix);
            }
        }
    }
}

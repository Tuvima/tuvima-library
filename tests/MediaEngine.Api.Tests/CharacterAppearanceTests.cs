using Dapper;
using MediaEngine.Application.Details.Internals;
using MediaEngine.Application.Services;
using MediaEngine.Domain;
using MediaEngine.Storage;

namespace MediaEngine.Api.Tests;

public sealed class CharacterAppearanceTests
{
    [Fact]
    public async Task DirectBookCreditAndReverseFilmAppearanceLinkOnlyOnExactVisibleWorkIdentity()
    {
        DapperConfiguration.Configure();
        var root = Directory.CreateTempSubdirectory("appearance-graph-");
        try
        {
            using var db = new DatabaseConnection(Path.Combine(root.FullName, "library.db"));
            db.InitializeSchema();
            db.RunStartupChecks();
            using var conn = db.CreateConnection();
            var character = Guid.NewGuid();
            await conn.ExecuteAsync("""
                INSERT INTO fictional_entities (id,wikidata_qid,label,entity_sub_type,created_at)
                    VALUES (@character,'Q555','Traveller','Character',CURRENT_TIMESTAMP);
                """, new { character });
            var files = new List<ViewerCatalogueFile>();
            foreach (var (kind, title, qid, scope, role) in new[]
                { ("Books", "Novel", "Q101", "work", ""), ("Movies", "Film", "Q102", "work", "lead"),
                  ("Comics", "Other issue", "Q103", "series", "guest"), ("Comics", "Cover", "Q104", "work", "cover"),
                  ("Audiobooks", "Spoken edition", "Q105", "work", "guest") })
            {
                var work = Guid.NewGuid();
                var asset = Guid.NewGuid();
                await conn.ExecuteAsync("""
                    INSERT INTO works(id,media_type,curator_state,ready_at,wikidata_qid)
                    VALUES (@work,@kind,'accepted',CURRENT_TIMESTAMP,@qid);
                    INSERT INTO editions(id,work_id,format_label) VALUES (@edition,@work,'test');
                    INSERT INTO media_assets(id,edition_id,content_hash,file_path_root,presented_at)
                    VALUES (@asset,@edition,@title,@title,CURRENT_TIMESTAMP);
                    INSERT INTO canonical_values(entity_id,key,value,last_scored_at) VALUES
                        (@work,'title',@title,CURRENT_TIMESTAMP),(@asset,'wikidata_qid_scope',@scope,CURRENT_TIMESTAMP);
                    """, new { work, kind, qid, edition = Guid.NewGuid(), asset, title, scope });
                if (kind == "Books")
                {
                    await conn.ExecuteAsync("""
                        INSERT INTO canonical_value_arrays(entity_id,key,ordinal,value,value_qid)
                        VALUES (@asset,'characters',0,'Traveller','Q555')
                        """, new { asset });
                }
                else
                {
                    await conn.ExecuteAsync("""
                        INSERT INTO fictional_entity_work_links(id,appearance_key,entity_id,work_qid,link_type,appearance_role)
                        VALUES (@id,@qid,@character,@qid,@link,@role)
                        """, new { id = Guid.NewGuid(), qid, character, link = kind == "Movies" ? "portrayed_in" : "appears_in", role });
                }

                files.Add(new(work, asset, DateTimeOffset.UtcNow));
            }
            var viewer = new ViewerCatalogue(files);
            var reached = files.Take(4).Select(x => x.WorkId).ToHashSet();
            var read = (int i) => CharacterAppearanceReader.Read(conn, files[i].WorkId, [files[i].AssetId], viewer, default, reached);
            Assert.Equal("Film", Assert.Single(Assert.Single(read(0)).AlsoIn).Title);
            Assert.Equal("Novel", Assert.Single(Assert.Single(read(1)).AlsoIn).Title);
            Assert.Empty(read(2));
            Assert.Empty(read(3));
            Assert.Empty(read(4));
            // A typed external alias can bridge the comic to a screen appearance. Removing the
            // observation must break the link even if the last scored text is still on disk.
            var graphic = new ViewerCatalogueFile(Guid.NewGuid(), Guid.NewGuid(), DateTimeOffset.UtcNow);
            await conn.ExecuteAsync("""
                INSERT INTO works(id,media_type,curator_state,ready_at) VALUES (@work,'Comics','accepted',CURRENT_TIMESTAMP);
                INSERT INTO editions(id,work_id,format_label) VALUES (@edition,@work,'CBZ');
                INSERT INTO media_assets(id,edition_id,content_hash,file_path_root,presented_at)
                VALUES (@asset,@edition,'comic','comic',CURRENT_TIMESTAMP);
                INSERT INTO canonical_values(entity_id,key,value,last_scored_at,winning_provider_id) VALUES
                    (@asset,'title','Guest issue',CURRENT_TIMESTAMP,@comic),
                    (@character,'character_external_alias','cv:42',CURRENT_TIMESTAMP,@wd);
                INSERT INTO metadata_claims(id,entity_id,provider_id,claim_key,claim_value) VALUES
                    (@observation,@character,@wd,'character_external_alias','cv:42'),
                    (@guest,@asset,@comic,'comicvine_character','42|Different label');
                """, new
            {
                work = graphic.WorkId,
                asset = graphic.AssetId,
                edition = Guid.NewGuid(),
                character,
                comic = WellKnownProviders.ComicVine,
                wd = WellKnownProviders.Wikidata,
                observation = Guid.NewGuid(),
                guest = Guid.NewGuid()
            });
            files.Add(graphic);
            viewer = new ViewerCatalogue(files);
            reached.Add(graphic.WorkId);
            Assert.Equal(2, Assert.Single(read(5)).AlsoIn.Count);
            Assert.Contains(Assert.Single(read(1)).AlsoIn, x => x.Title == "Guest issue");
            await conn.ExecuteAsync("UPDATE metadata_claims SET is_current=0 WHERE entity_id=@character", new { character });
            Assert.Empty(Assert.Single(read(5)).AlsoIn);
            await conn.ExecuteAsync("UPDATE works SET wikidata_qid='Q999' WHERE id=@id", new { id = files[1].WorkId });
            Assert.Empty(Assert.Single(read(0)).AlsoIn);
            await conn.ExecuteAsync("INSERT INTO fictional_entity_user_overrides(entity_id,is_hidden) VALUES (@character,1)", new { character });
            Assert.Empty(read(0));
        }
        finally { root.Delete(true); }
    }

    [Fact]
    public async Task GuestAppearancesRequireCurrentEvidenceForBothVisibleIssues()
    {
        DapperConfiguration.Configure();
        var root = Directory.CreateTempSubdirectory("appearance-test-");
        try
        {
            using var db = new DatabaseConnection(Path.Combine(root.FullName, "library.db"));
            db.InitializeSchema();
            db.RunStartupChecks();
            using var conn = db.CreateConnection();
            var files = new List<ViewerCatalogueFile>();
            foreach (var (title, character) in new[]
                { ("Guest issue", "1|Spider-Man"), ("Neighbour", "2|Daredevil"), ("Another run", "1|Spider-Man"),
                  ("Same name", "3|Spider-Man"), ("Restricted", "1|Spider-Man") })
            {
                var work = Guid.NewGuid();
                var asset = Guid.NewGuid();
                await conn.ExecuteAsync("""
                    INSERT INTO works (id,media_type,curator_state,ready_at) VALUES (@work,'Comics','accepted',CURRENT_TIMESTAMP);
                    INSERT INTO editions (id,work_id,format_label) VALUES (@edition,@work,'CBZ');
                    INSERT INTO media_assets (id,edition_id,content_hash,file_path_root,presented_at)
                    VALUES (@asset,@edition,@title,@title,CURRENT_TIMESTAMP);
                    INSERT INTO canonical_values (entity_id,key,value,last_scored_at) VALUES (@asset,'title',@title,CURRENT_TIMESTAMP);
                    INSERT INTO metadata_claims (id,entity_id,provider_id,claim_key,claim_value)
                    VALUES (@id,@asset,@provider,'comicvine_character',@character);
                    """, new { work, asset, edition = Guid.NewGuid(), title, character, id = Guid.NewGuid(), provider = WellKnownProviders.ComicVine });
                files.Add(new(work, asset, DateTimeOffset.UtcNow));
            }
            var viewer = new ViewerCatalogue(files.Take(4));
            var guest = files[0];
            var read = () => CharacterAppearanceReader.Read(conn, guest.WorkId, [guest.AssetId], viewer, default, viewer.WorkIds);
            var appearance = Assert.Single(read());
            Assert.Equal("Spider-Man", appearance.Name);
            Assert.Equal("Another run", Assert.Single(appearance.AlsoIn).Title);
            Assert.Empty(CharacterAppearanceReader.Read(conn, guest.WorkId, [guest.AssetId], ViewerCatalogue.Nothing, default, viewer.WorkIds));
            var restricted = CharacterAppearanceReader.Read(conn, guest.WorkId, [guest.AssetId], viewer,
                default, new HashSet<Guid> { guest.WorkId });
            Assert.Empty(Assert.Single(restricted).AlsoIn);
            await conn.ExecuteAsync("UPDATE metadata_claims SET is_current=0 WHERE entity_id=@asset", new { asset = files[2].AssetId });
            Assert.Empty(Assert.Single(read()).AlsoIn);
        }
        finally { root.Delete(true); }
    }
}

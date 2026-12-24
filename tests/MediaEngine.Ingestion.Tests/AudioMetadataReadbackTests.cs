using MediaEngine.Ingestion.Contracts;
using MediaEngine.Storage.Services;
using Microsoft.Extensions.Logging.Abstractions;

namespace MediaEngine.Ingestion.Tests;

public sealed class AudioMetadataReadbackTests
{
    [Fact]
    public async Task Mp3Id3v2_ReopenedFileMatchesEveryRequestedField()
    {
        var path = await CreateDisposableMp3Async();
        try
        {
            var tagger = new AudioMetadataTagger(NullLogger<AudioMetadataTagger>.Instance,
                new MediaTypeExtensionCatalog());
            var tags = new Dictionary<string, string>
            {
                ["title"] = "A Song",
                ["artist"] = "An Artist",
                ["album"] = "An Album",
                ["track_number"] = "02",
                ["narrator"] = "A Narrator",
                ["genre"] = "Rock",
                ["description"] = "A description",
                ["year"] = "2026",
                ["publisher"] = "A Publisher",
                ["isbn"] = "9781234567890",
                ["asin"] = "B001TEST",
                ["audible_id"] = "AUD-123",
                ["apple_books_id"] = "BOOK-123",
                ["apple_music_id"] = "SONG-123",
                ["apple_music_collection_id"] = "ALBUM-123",
                ["apple_artist_id"] = "ARTIST-123",
                ["musicbrainz_id"] = Guid.NewGuid().ToString("D"),
                ["wikidata_qid"] = "Q123",
            };

            await tagger.WriteTagsAsync(path, tags);
            var result = await ((IMetadataTagger)tagger).VerifyTagsAsync(path, tags);
            Assert.True(result.IsVerified, result.Reason);
            Assert.False(File.Exists(path + BackedUpMetadataTagger.BackupSuffix));
        }
        finally { DeleteFixture(path); }
    }

    [Fact]
    public async Task Mp3Id3v2_MismatchedRequestIsUnverified()
    {
        var path = await CreateDisposableMp3Async();
        try
        {
            var tagger = new AudioMetadataTagger(NullLogger<AudioMetadataTagger>.Instance,
                new MediaTypeExtensionCatalog());
            await tagger.WriteTagsAsync(path, new Dictionary<string, string>
            {
                ["title"] = "Saved title",
                ["album"] = "Saved album",
            });

            var mismatched = await tagger.VerifyTagsAsync(path, new Dictionary<string, string>
            {
                ["title"] = "Different title",
                ["album"] = "Saved album",
            });
            Assert.False(mismatched.IsVerified);
            Assert.Contains("title", mismatched.Reason);

        }
        finally { DeleteFixture(path); }
    }

    [Fact]
    public async Task ConflictingAudioAliasesFailBeforeFileMutation()
    {
        var path = await CreateDisposableMp3Async();
        try
        {
            var tagger = new AudioMetadataTagger(NullLogger<AudioMetadataTagger>.Instance,
                new MediaTypeExtensionCatalog());
            var original = await File.ReadAllBytesAsync(path);
            IReadOnlyDictionary<string, string>[] conflicts =
            [
                new Dictionary<string, string> { ["author"] = "A", ["artist"] = "B" },
                new Dictionary<string, string> { ["album"] = "A", ["series"] = "B" },
                new Dictionary<string, string> { ["track_number"] = "1", ["series_position"] = "2" },
            ];
            foreach (var conflict in conflicts)
            {
                await Assert.ThrowsAsync<NotSupportedException>(() => tagger.WriteTagsAsync(path, conflict));
                Assert.Equal(original, await File.ReadAllBytesAsync(path));
                Assert.False(File.Exists(path + BackedUpMetadataTagger.BackupSuffix));
            }
        }
        finally { DeleteFixture(path); }
    }

    [Fact]
    public async Task FailedMp3ReadbackRestoresBackupBeforeReturning()
    {
        var path = await CreateDisposableMp3Async();
        try
        {
            var tagger = new AudioMetadataTagger(NullLogger<AudioMetadataTagger>.Instance,
                new MediaTypeExtensionCatalog());
            await tagger.WriteTagsAsync(path, new Dictionary<string, string> { ["title"] = "Original" });
            var original = await File.ReadAllBytesAsync(path);

            // The writer does not create a custom ID frame for an empty value.
            // It saves the changed title first, then read-back must fail and
            // the backup must restore the exact original bytes.
            await Assert.ThrowsAsync<InvalidDataException>(() => tagger.WriteTagsAsync(path,
                new Dictionary<string, string> { ["title"] = "Changed", ["isbn"] = "" }));
            Assert.Equal(original, await File.ReadAllBytesAsync(path));
            Assert.True(File.Exists(path + BackedUpMetadataTagger.BackupSuffix));
            using var reopened = TagLib.File.Create(path);
            Assert.Equal("Original", reopened.Tag.Title);
        }
        finally { DeleteFixture(path); }
    }

    [Fact]
    public async Task OtherAudioFormatsRemainUnverifiedWithoutAProvenReader()
    {
        IMetadataTagger tagger = new AudioMetadataTagger(NullLogger<AudioMetadataTagger>.Instance,
            new MediaTypeExtensionCatalog());
        var result = await tagger.VerifyTagsAsync("unopened.opus",
            new Dictionary<string, string> { ["title"] = "A Song" });
        Assert.False(result.IsVerified);
    }

    [Theory]
    [InlineData(".mp3", 3)]
    [InlineData(".mp3", 4)]
    [InlineData(".flac", 0)]
    [InlineData(".ogg", 0)]
    [InlineData(".opus", 0)]
    [InlineData(".m4a", 0)]
    public async Task PortableMusicTags_RoundTripDistinctIdentitiesAndCredits(string extension, int version)
    {
        var path = version > 0 ? await CreateDisposableMp3Async()
            : Path.Combine(Path.GetTempPath(), $"portable_{Guid.NewGuid():N}{extension}");
        try
        {
            if (version > 0)
            {
                using var mp3 = TagLib.File.Create(path);
                var id3 = (TagLib.Id3v2.Tag)mp3.GetTag(TagLib.TagTypes.Id3v2, true);
                id3.Version = (byte)version;
                id3.Title = "Existing";
                mp3.Save();
            }
            else
            {
                var suffix = extension == ".opus" ? "-opus.ogg" : extension;
                File.Copy(Path.Combine(AppContext.BaseDirectory, "Fixtures", "metadata-readback" + suffix), path);
            }
            var tagger = new AudioMetadataTagger(NullLogger<AudioMetadataTagger>.Instance, new MediaTypeExtensionCatalog());
            var tags = new Dictionary<string, string>
            {
                ["musicbrainz_recording_id"] = Guid.NewGuid().ToString(),
                ["musicbrainz_release_track_id"] = Guid.NewGuid().ToString(),
                ["musicbrainz_release_id"] = Guid.NewGuid().ToString(),
                ["musicbrainz_release_group_id"] = Guid.NewGuid().ToString(),
                ["musicbrainz_track_artist_ids"] = version == 3 ? Guid.NewGuid().ToString() : $"{Guid.NewGuid()};{Guid.NewGuid()}",
                ["musicbrainz_album_artist_ids"] = Guid.NewGuid().ToString(),
                ["album_artist"] = "Earth, Wind & Fire",
                ["composer"] = "Score Composer",
                ["isrc"] = "USAAA0000001",
                ["disc_number"] = "02",
                ["disc_count"] = "3",
                ["track_number"] = "1",
                ["disc_track_count"] = "8",
            };
            await tagger.WriteTagsAsync(path, tags);
            var readback = await tagger.VerifyTagsAsync(path, tags);
            Assert.True(readback.IsVerified, readback.Reason);
            var result = await new MediaEngine.Processors.Processors.AudioProcessor().ProcessAsync(path);
            foreach (var (key, value) in tags)
            {
                Assert.Contains(result.Claims, claim => claim.Key == key && claim.Value == (value == "02" ? "2" : value));
            }
        }
        finally { DeleteFixture(path); }
    }

    [Fact]
    public async Task RejectsGenericIdentifiersInRecordingFieldBeforeBackup()
    {
        var path = await CreateDisposableMp3Async();
        try
        {
            var tagger = new AudioMetadataTagger(NullLogger<AudioMetadataTagger>.Instance, new MediaTypeExtensionCatalog());
            await Assert.ThrowsAsync<FormatException>(() => tagger.WriteTagsAsync(path,
                new Dictionary<string, string> { ["musicbrainz_recording_id"] = "Q42" }));
            Assert.False(File.Exists(path + BackedUpMetadataTagger.BackupSuffix));
        }
        finally { DeleteFixture(path); }
    }

    [Fact]
    public async Task PortableWrite_PreservesUnknownTagsAndMultipleCreditsAndRejectsFlattening()
    {
        var path = Path.Combine(Path.GetTempPath(), $"portable_{Guid.NewGuid():N}.flac");
        try
        {
            File.Copy(Path.Combine(AppContext.BaseDirectory, "Fixtures", "metadata-readback.flac"), path);
            using (var original = TagLib.File.Create(path))
            {
                var xiph = (TagLib.Ogg.XiphComment)original.GetTag(TagLib.TagTypes.Xiph, true);
                xiph.Performers = ["AC/DC", "Earth, Wind & Fire"];
                xiph.Genres = ["Rock", "Soul"];
                xiph.SetField("COLLECTOR_NOTE", "untouched");
                original.Save();
            }
            var tagger = new AudioMetadataTagger(NullLogger<AudioMetadataTagger>.Instance, new MediaTypeExtensionCatalog());
            var fields = new Dictionary<string, string>
            {
                ["artist"] = "AC/DC",
                ["author"] = "AC/DC",
                ["genre"] = "Rock",
                ["musicbrainz_release_id"] = Guid.NewGuid().ToString(),
                ["musicbrainz_id"] = Guid.NewGuid().ToString(),
                ["wikidata_qid"] = "Q42",
            };
            var originalBytes = await File.ReadAllBytesAsync(path);
            await tagger.WriteTagsAsync(path, fields);
            await tagger.WriteTagsAsync(path, fields);
            Assert.Equal(originalBytes, await File.ReadAllBytesAsync(path + AudioMetadataTagger.PortableOriginalSuffix));
            Assert.False(File.Exists(path + BackedUpMetadataTagger.BackupSuffix));
            using (var reopened = TagLib.File.Create(path))
            {
                var xiph = (TagLib.Ogg.XiphComment)reopened.GetTag(TagLib.TagTypes.Xiph, false);
                Assert.Equal(["AC/DC", "Earth, Wind & Fire"], xiph.Performers);
                Assert.Equal(["Rock", "Soul"], xiph.Genres);
                Assert.Equal("untouched", Assert.Single(xiph.GetField("COLLECTOR_NOTE")));
                Assert.Equal(fields["musicbrainz_release_id"], Assert.Single(xiph.GetField("MUSICBRAINZ_ALBUMID")));
                Assert.Empty(xiph.GetField("MUSICBRAINZ_TRACKID"));
            }
            var result = await new MediaEngine.Processors.Processors.AudioProcessor().ProcessAsync(path);
            Assert.Contains(result.Claims, row => row.Key == "artist" && row.Value == "Earth, Wind & Fire");
            Assert.Contains(result.Claims, row => row.Key == "genre" && row.Value == "Soul");
            var before = await File.ReadAllBytesAsync(path);
            fields["author"] = fields["artist"] = "Only one";
            await Assert.ThrowsAsync<NotSupportedException>(() => tagger.WriteTagsAsync(path, fields));
            Assert.Equal(before, await File.ReadAllBytesAsync(path));
        }
        finally { DeleteFixture(path); }
    }

    private static async Task<string> CreateDisposableMp3Async()
    {
        var path = Path.Combine(Path.GetTempPath(), $"tuvima_readback_{Guid.NewGuid():N}.mp3");
        var frame = new byte[417];
        frame[0] = 0xff;
        frame[1] = 0xfb;
        frame[2] = 0x90;
        frame[3] = 0x64;
        await File.WriteAllBytesAsync(path, Enumerable.Range(0, 8).SelectMany(_ => frame).ToArray());
        return path;
    }

    private static void DeleteFixture(string path)
    {
        File.Delete(path + AudioMetadataTagger.PortableOriginalSuffix);
        if (File.Exists(path))
        {
            File.Delete(path);
        }
        if (File.Exists(path + BackedUpMetadataTagger.BackupSuffix))
        {
            File.Delete(path + BackedUpMetadataTagger.BackupSuffix);
        }
    }
}

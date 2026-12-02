using MediaEngine.Domain.Configuration;
using MediaEngine.Domain.Enums;
using MediaEngine.Ingestion.Contracts;
using MediaEngine.Storage.LiveTv;

namespace MediaEngine.Application.LiveTv;

/// <summary>Where recordings are saved and which TV library they are filed into.</summary>
public sealed record RecordingDestination(string Folder, string LibraryId, string LibraryName, string SourceId);

/// <summary>
/// The place recordings go (spec live-tv-and-dvr D5). The administrator picks a folder, and it must sit inside a Managed folder of a TV library, so
/// the files are ordinary TV files in the library's own tree that the library moves and names by itself. There is no second storage system.
/// </summary>
public sealed class LiveTvRecordingSettingsService(LiveTvRecordingRepository recordings, ILibraryFolderResolver libraries, TimeProvider clock)
{
    private const string PickATvFolder = "Pick a folder inside one of your TV libraries, so recordings are filed there like any other TV.";

    /// <summary>The destination, or null when no folder was chosen or the library behind it is gone (then recording is not set up).</summary>
    public async Task<RecordingDestination?> GetAsync(CancellationToken ct)
    {
        var saved = await recordings.GetSettingsAsync(ct).ConfigureAwait(false);
        if (saved is not { RecordingsFolder: { Length: > 0 } folder })
        {
            return null;
        }

        var resolved = libraries.ResolveSourceForPath(folder);
        return resolved is null || !IsTvLibrary(resolved.Library)
            ? null
            : new RecordingDestination(folder, resolved.Library.Id, resolved.Library.Name, resolved.Source.Id);
    }

    /// <summary>Saves a folder after checking it, or refuses with a plain sentence.</summary>
    public async Task<RecordingDestination> SetFolderAsync(string folder, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(folder) || !Path.IsPathRooted(folder))
        {
            throw new LiveTvRefusedException(LiveTvRefusal.BadRequest, "Pick a folder on this computer.");
        }

        var full = Path.GetFullPath(folder.Trim());
        if (!Directory.Exists(full))
        {
            throw new LiveTvRefusedException(LiveTvRefusal.BadRequest, "That folder does not exist.");
        }

        var resolved = libraries.ResolveSourceForPath(full);
        if (resolved is null || !IsTvLibrary(resolved.Library))
        {
            throw new LiveTvRefusedException(LiveTvRefusal.BadRequest, PickATvFolder);
        }

        if (!resolved.Source.AllowsFileMutation)
        {
            throw new LiveTvRefusedException(
                LiveTvRefusal.BadRequest, "That folder is read-only. Pick a folder Library manages, so it can file recordings there by itself.");
        }

        var probe = Path.Combine(full, $".tuvima-write-test-{Guid.NewGuid():N}");
        try
        {
            await File.WriteAllBytesAsync(probe, [0], ct).ConfigureAwait(false);
            File.Delete(probe);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            throw new LiveTvRefusedException(LiveTvRefusal.BadRequest, "Library cannot write to that folder. Check its permissions and try again.");
        }

        await recordings.SaveSettingsAsync(new LiveTvRecordingSettings
        {
            RecordingsFolder = full,
            DestinationLibraryId = resolved.Library.Id,
            DestinationSourceId = resolved.Source.Id,
            UpdatedAt = clock.GetUtcNow(),
        }, ct).ConfigureAwait(false);
        return new RecordingDestination(full, resolved.Library.Id, resolved.Library.Name, resolved.Source.Id);
    }

    private static bool IsTvLibrary(Ingestion.Models.LibraryFolderEntry library) =>
        library.MediaTypes.Contains(MediaType.TV)
        && !string.Equals(library.Kind, LibraryKinds.Personal, StringComparison.OrdinalIgnoreCase)
        && !string.Equals(library.Area, LibraryAreas.View, StringComparison.OrdinalIgnoreCase);
}

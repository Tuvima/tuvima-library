namespace MediaEngine.Application.Playback.MobileVersions;

/// <summary>What happened to a version's files.</summary>
public enum MobileVersionFileOutcome
{
    /// <summary>The copy (and its side files) was deleted.</summary>
    Deleted,

    /// <summary>There was no file to delete.</summary>
    NothingToDelete,

    /// <summary>The file was left alone because Library may not delete it: it is not a copy Library made beside this film, or its folder is not Managed.</summary>
    Refused,

    /// <summary>A file could not be deleted (in use, or no permission); nothing is lost and it can be tried again.</summary>
    Failed,
}

/// <summary>The result of <see cref="MobileVersionFileRemover.Remove"/>, with a plain reason when it was not done.</summary>
public sealed record MobileVersionFileRemoval(MobileVersionFileOutcome Outcome, string? Reason = null)
{
    /// <summary>True when nothing is left on disk for the version (deleted, or there was nothing).</summary>
    public bool IsGone => Outcome is MobileVersionFileOutcome.Deleted or MobileVersionFileOutcome.NothingToDelete;
}

/// <summary>
/// The one place that deletes the files of a mobile version (spec D15, D16), with the data-loss guard: a file is deleted only when it is exactly the
/// copy Library makes beside its film (<c>Title (Year) - Mobile.mp4</c> or <c>- High.mp4</c>, named by <see cref="VersionNaming"/>, in the film's own
/// folder) and that folder is still Managed. An original film file is never deleted, and neither is anything a person put there under another name.
/// </summary>
public sealed class MobileVersionFileRemover(MobileVersionFolderPolicy policy)
{
    /// <summary>The only path a version of this film may have: beside the film, named by <see cref="VersionNaming"/>.</summary>
    public static string ExpectedPath(string filmFilePath, VersionLabel label) =>
        Path.Combine(
            Path.GetDirectoryName(Path.GetFullPath(filmFilePath)) ?? string.Empty,
            VersionNaming.Name(Path.GetFileNameWithoutExtension(filmFilePath), label));

    /// <summary>
    /// True when <paramref name="versionPath"/> is exactly the copy Library makes for this film and label: the same folder, the exact name, and an
    /// <c>.mp4</c> that is not the film itself.
    /// </summary>
    public static bool IsLibraryCopy(string filmFilePath, string? versionPath, VersionLabel label)
    {
        if (string.IsNullOrWhiteSpace(filmFilePath) || string.IsNullOrWhiteSpace(versionPath))
        {
            return false;
        }

        var film = Path.GetFullPath(filmFilePath);
        var candidate = Path.GetFullPath(versionPath);
        if (string.Equals(film, candidate, StringComparison.OrdinalIgnoreCase)
            || !candidate.EndsWith(VersionNaming.Extension, StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        return string.Equals(ExpectedPath(film, label), candidate, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>
    /// Deletes the copy recorded at <paramref name="recordedPath"/>, its side subtitle files and the half-written <c>.partial</c> beside it, when every
    /// guard holds. Nothing is deleted in a folder that is not Managed. A file that cannot be deleted is <see cref="MobileVersionFileOutcome.Failed"/>, not an exception.
    /// </summary>
    public MobileVersionFileRemoval Remove(string filmFilePath, VersionLabel label, string? recordedPath)
    {
        if (policy.UnavailableReason(filmFilePath) is { } reason)
        {
            return string.IsNullOrWhiteSpace(recordedPath)
                ? new MobileVersionFileRemoval(MobileVersionFileOutcome.NothingToDelete)
                : new MobileVersionFileRemoval(MobileVersionFileOutcome.Refused, $"the film's {reason}");
        }

        var expected = ExpectedPath(filmFilePath, label);
        var deleted = false;
        try
        {
            var partial = expected + ".partial";
            if (File.Exists(partial))
            {
                File.Delete(partial);
                deleted = true;
            }

            if (string.IsNullOrWhiteSpace(recordedPath))
            {
                return new MobileVersionFileRemoval(deleted ? MobileVersionFileOutcome.Deleted : MobileVersionFileOutcome.NothingToDelete);
            }

            if (!IsLibraryCopy(filmFilePath, recordedPath, label))
            {
                return new MobileVersionFileRemoval(MobileVersionFileOutcome.Refused, "the file is not the copy Library made beside its film");
            }

            if (File.Exists(expected))
            {
                File.Delete(expected);
                deleted = true;
            }

            var folder = Path.GetDirectoryName(expected);
            if (!string.IsNullOrEmpty(folder) && Directory.Exists(folder))
            {
                foreach (var subtitle in Directory.EnumerateFiles(folder, Path.GetFileNameWithoutExtension(expected) + ".*.vtt"))
                {
                    File.Delete(subtitle);
                    deleted = true;
                }
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return new MobileVersionFileRemoval(MobileVersionFileOutcome.Failed, ex.Message);
        }

        return new MobileVersionFileRemoval(deleted ? MobileVersionFileOutcome.Deleted : MobileVersionFileOutcome.NothingToDelete);
    }
}

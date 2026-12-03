using MediaEngine.Application.Security;
using MediaEngine.Ingestion.Contracts;
using TestPathRequest = MediaEngine.Contracts.Settings.TestPathRequest;
using TestPathResponse = MediaEngine.Contracts.Settings.PathTestResultDto;

namespace MediaEngine.Application.Settings;

/// <summary>Probes a folder path for the setup screens: does it exist, can it be read, and, inside a managed library folder only, can it be written to.</summary>
internal sealed class PathProbeService(ILibraryFolderResolver resolver)
{
    public SettingsOutcome<TestPathResponse> Test(TestPathRequest request)
    {
        var path = request.Path ?? string.Empty;

        // Path traversal validation.
        var pathError = PathValidator.Validate(path);
        if (pathError is not null)
        {
            return SettingsOutcome.BadRequest(pathError);
        }

        var exists = Directory.Exists(path);
        bool hasRead = false;
        bool hasWrite = false;

        if (exists)
        {
            // Read probe: attempt to enumerate at least one entry.
            try
            {
                // ReSharper disable once ReturnValueOfPureMethodIsNotUsed — intentional probe.
                Directory.EnumerateFileSystemEntries(path).Any();
                hasRead = true;
            }
            catch { /* access denied or I/O error */ }

            // Write probe: create and immediately delete a sentinel file.
            var sourcePolicy = resolver.ResolveSourceForPath(path);
            if (sourcePolicy?.Source.AllowsFileMutation == true)
            {
                try
                {
                    var probe = Path.Combine(path, $".tuvima_probe_{Guid.NewGuid():N}");
                    File.WriteAllText(probe, string.Empty);
                    File.Delete(probe);
                    hasWrite = true;
                }
                catch { /* read-only file system or access denied */ }
            }
        }

        return new TestPathResponse
        {
            Path = path,
            Exists = exists,
            HasRead = hasRead,
            HasWrite = hasWrite,
        };
    }
}

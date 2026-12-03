using MediaEngine.Application.Security;
using MediaEngine.Application.Settings;
using MediaEngine.Domain.Configuration;
using MediaEngine.Ingestion.Contracts;
using MediaEngine.Storage.Configuration;

namespace MediaEngine.Application.Settings;

/// <summary>
/// The checks a libraries configuration has to pass before it is saved: where the folders point, whether the View storage is valid and
/// stays put, and whether every source folder and template can be used. Shared by the library settings, the single-library edits and setup.
/// </summary>
internal static class LibraryConfigurationValidation
{
    internal static string? ValidateConfiguredPaths(LibrariesConfiguration config)
    {
        foreach (var path in config.Libraries.SelectMany(library => library.Sources).Select(source => source.Path))
        {
            var error = PathValidator.Validate(path);
            if (error is not null)
            {
                return error;
            }
        }

        return null;
    }

    internal static string? ValidateLibrarySources(
        LibrariesConfiguration config,
        ServerFolderBrowserService folders,
        IFileOrganizer organizer)
    {
        try
        {
            foreach (var library in config.Libraries)
            {
                if (library.OrganizationPolicy.Mode == LibraryOrganizationModes.Custom
                    && organizer.ValidateTemplate(library.OrganizationPolicy.CustomTemplate ?? "", out var templateError) is null)
                {
                    return $"{library.Name}: {templateError}";
                }

                foreach (var source in library.Sources)
                {
                    var validation = folders.Validate(new MediaEngine.Contracts.Settings.ValidateServerFolderRequest
                    {
                        ManualPath = source.Path,
                        CurrentSourceId = source.Id,
                        SelectionMode = source.IsManaged ? MediaEngine.Contracts.Settings.ServerFolderSelectionModes.ManagedLibrary : MediaEngine.Contracts.Settings.ServerFolderSelectionModes.ExistingLibrary,
                    }, config);
                    if (!validation.CanSelect)
                    {
                        return validation.Issues.First(issue => issue.Severity == "error").Message;
                    }
                }
            }
            var rootValidation = folders.Validate(new MediaEngine.Contracts.Settings.ValidateServerFolderRequest
            {
                StorageLocationId = config.ViewStorage.StorageLocationId,
                RelativePath = config.ViewStorage.RelativeRoot,
                SelectionMode = MediaEngine.Contracts.Settings.ServerFolderSelectionModes.PersonalSpaceManaged,
            }, config);
            return rootValidation.CanSelect ? null : rootValidation.Issues.First(issue => issue.Severity == "error").Message;
        }
        catch (Exception exception) when (exception is ServerFolderAccessException or ArgumentException or IOException)
        {
            return exception.Message;
        }
    }

    internal static string? ValidateViewRootChange(LibrariesConfiguration current, LibrariesConfiguration proposed)
    {
        try
        {
            static string Root(LibrariesConfiguration value) => Path.GetFullPath(Path.Combine(
                value.StorageLocations.First(location => location.Id == value.ViewStorage.StorageLocationId).Path,
                value.ViewStorage.RelativeRoot));
            var before = Root(current);
            var after = Root(proposed);
            if (!string.Equals(before, after, OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal)
                && Directory.Exists(before) && Directory.EnumerateFileSystemEntries(before).Any())
            {
                return "The current View root contains Personal Space folders. Changing roots would leave those files behind. Keep the current root; relocation is not available.";
            }

            return null;
        }
        catch (Exception exception) when (exception is ArgumentException or InvalidOperationException or IOException or UnauthorizedAccessException)
        {
            return $"View storage could not be checked: {exception.Message}";
        }
    }

    internal static string? ValidateViewStorage(LibrariesConfiguration config)
    {
        if (!string.Equals(config.SchemaVersion, LibrariesConfiguration.CurrentSchemaVersion, StringComparison.Ordinal))
        {
            return $"libraries.json must use schema_version {LibrariesConfiguration.CurrentSchemaVersion}.";
        }

        if (config.Libraries.Any(library =>
                string.Equals(library.Kind, LibraryKinds.Personal, StringComparison.OrdinalIgnoreCase)))
        {
            return "Personal Spaces are profile-owned and must not be configured as libraries.";
        }

        var storage = config.StorageLocations.FirstOrDefault(candidate =>
            string.Equals(candidate.Id, config.ViewStorage.StorageLocationId, StringComparison.OrdinalIgnoreCase));
        if (storage is null)
        {
            return "View storage must reference a configured storage location.";
        }

        if (!storage.AllowWrite)
        {
            return "View storage must reference a writable storage location.";
        }

        var relative = config.ViewStorage.RelativeRoot?.Trim();
        if (string.IsNullOrWhiteSpace(relative) || Path.IsPathRooted(relative))
        {
            return "View storage relative_root must be a non-empty relative path.";
        }

        var resolved = Path.GetFullPath(Path.Combine(Path.GetFullPath(storage.Path), relative));
        var parent = Path.GetRelativePath(Path.GetFullPath(storage.Path), resolved);
        if (parent == ".." || parent.StartsWith(".." + Path.DirectorySeparatorChar, StringComparison.Ordinal)
                           || Path.IsPathRooted(parent))
        {
            return "View storage relative_root must remain within its storage location.";
        }

        return null;
    }
}

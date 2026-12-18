using MediaEngine.Contracts.LocalAssets;
using MediaEngine.Domain.PersonalMedia;
using MediaEngine.Domain.Services;
using MediaEngine.Storage.Contracts;

namespace MediaEngine.Application.LocalAssets.Intake;

public sealed partial class ViewIntakeFiler
{
    internal async Task<LocalAssetUpsertResult?> FileCompanionAsync(Guid target, ViewTransferRequest request,
        Func<Stream> open, CancellationToken ct)
    {
        await Gate.WaitAsync(ct);
        try
        {
            var stage = await ResolveStageAsync(IntakeDestination.Person(target), ct);
            if (stage is null || !storage.CanReceiveTransfer(true) || request.CompanionOf is not { } digest ||
                (tidy != null && await tidy.IsLibraryBeingTidiedAsync(stage.Space.LibraryId, ct)))
            {
                return null;
            }

            var original = assets.FindPrimaryContent(IntakeDestination.Personal, stage.Space.LibraryId, stage.Space.Id, digest, ct);
            if (original is not { InTrash: false } ||
                assets.ResolveContent(original.ItemId, LocalAssetFileRoles.Primary, ct) is not { } primary ||
                primary.OwnerProfileId != target || primary.LibraryId != stage.Space.LibraryId ||
                !ViewStorageService.Contains(stage.Root, primary.FilePath) ||
                ViewLibraryService.OwnKindOfFileName(primary.FilePath) != ViewContentKinds.Photos)
            {
                return null;
            }
            ViewStorageService.EnsureNoReparsePoints(Path.GetDirectoryName(primary.FilePath)!);
            if (File.GetAttributes(primary.FilePath).HasFlag(FileAttributes.ReparsePoint) ||
                await ViewLibraryService.HashAsync(primary.FilePath, ct) != digest)
            {
                return null;
            }

            var extension = Path.GetExtension(request.FileName).ToLowerInvariant();
            var path = primary.FilePath + ".tvpart-" + request.Sha256[..16] + extension;
            if (ViewLibraryService.CompanionParent(path) != primary.FilePath)
            {
                return null;
            }
            if (!File.Exists(path))
            {
                if (!FreeSpaceCheck.Check([request.TotalBytes], FreeBytesAt(stage.Root)).Fits)
                {
                    return null;
                }
                var working = Path.Combine(Path.GetDirectoryName(path)!, Guid.NewGuid().ToString("N") + ".uploading");
                try
                {
                    await using (var output = new FileStream(working, FileMode.CreateNew, FileAccess.Write, FileShare.None, 81920, true))
                    await using (var input = open())
                    {
                        await input.CopyToAsync(output, ct);
                    }
                    var type = ViewLibraryService.TryCreateCandidate(path)!.Type;
                    if (ViewFileIntegrity.Check(working, type.MediaKind, extension) != null)
                    {
                        return null;
                    }
                    File.Move(working, path);
                }
                finally
                {
                    TryDelete(working);
                }
            }

            var info = new FileInfo(path);
            if (info.Attributes.HasFlag(FileAttributes.ReparsePoint) || info.Length != request.TotalBytes ||
                await ViewLibraryService.HashAsync(path, ct) != request.Sha256 ||
                ViewFileIntegrity.Check(path, ViewLibraryService.TryCreateCandidate(path)!.Type.MediaKind) != null)
            {
                return null;
            }
            var indexed = await library.IndexPathAsync(stage.Space.LibraryId, path, target, ct);
            return indexed?.ItemId == primary.ItemId ? indexed : null;
        }
        finally
        {
            Gate.Release();
        }
    }
}

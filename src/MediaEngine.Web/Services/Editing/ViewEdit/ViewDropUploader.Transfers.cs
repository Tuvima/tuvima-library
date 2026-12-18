using System.Buffers;
using System.Net;
using System.Security.Cryptography;
using MediaEngine.Contracts.LocalAssets;
using MediaEngine.Web.Services.Integration;
using Microsoft.JSInterop;

namespace MediaEngine.Web.Services.Editing;

public sealed partial class ViewDropUploader
{
    private const int ChunkBytes = 4 * 1024 * 1024;

    private async Task<ViewUploadResult> UploadFileAsync(Pick pick, Entry entry, CancellationToken ct)
    {
        var file = entry.File;
        if (_documents || file.Size <= ChunkBytes || !IsPhotoOrVideo(file.Name))
        {
            await using var handle = pick.Handles is null ? null :
                await pick.Handles.InvokeAsync<IJSStreamReference>("open", ct, entry.Index);
            await using var stream = handle is null ? file.OpenReadStream(MaxFileBytes, ct)
                : await handle.OpenReadStreamAsync(MaxFileBytes, ct);
            ct.ThrowIfCancellationRequested();
            return await api.UploadViewMediaAsync(stream, file.Name, file.ContentType, ct);
        }

        entry.Resumable = true;
        if (entry.Digest is null)
        {
            Progress?.Invoke();
            var digest = await FingerprintAsync(pick, entry, ct);
            ct.ThrowIfCancellationRequested();
            entry.Digest = digest;
        }

        var input = new ViewTransferRequest(file.Name, file.Size, entry.Digest);
        for (var retry = 0; ; retry++)
        {
            try
            {
                await CheckGalleryAsync(ct);
                var session = await api.OpenViewTransferAsync(input, ct);
                ct.ThrowIfCancellationRequested();
                Validate(session, entry);
                entry.SessionId = session.Id;
                entry.Offset = session.Offset;
                Progress?.Invoke();

                if (session.Offset < file.Size)
                {
                    session = await SendChunksAsync(pick, entry, session, ct);
                }
                if (!session.Complete)
                {
                    await CheckGalleryAsync(ct);
                    session = await api.CompleteViewTransferAsync(session.Id, ct);
                    ct.ThrowIfCancellationRequested();
                    Validate(session, entry);
                    if (!session.Complete)
                    {
                        throw new IOException("Missing upload receipt.");
                    }
                }
                return new(true, session.Result);
            }
            catch (HttpRequestException ex) when (ex.StatusCode is HttpStatusCode.Forbidden or HttpStatusCode.Unauthorized)
            {
                return new(false, ErrorMessage: L["ViewDrop_AccessChanged"].Value);
            }
            catch (HttpRequestException ex) when (ex.StatusCode == HttpStatusCode.UnprocessableEntity)
            {
                ct.ThrowIfCancellationRequested();
                entry.Finished = true;
                return new(false, ErrorMessage: L["ViewDrop_Rejected"].Value);
            }
            catch (HttpRequestException ex) when (ex.StatusCode == HttpStatusCode.InsufficientStorage)
            {
                return new(false, ErrorMessage: L["ViewDrop_StorageFull"].Value);
            }
            catch (Exception ex) when (retry < 2 && !ct.IsCancellationRequested && Retryable(ex))
            {
                // Never replay the last write blindly. Open again to learn the durable offset or receipt.
                await Task.Delay(TimeSpan.FromMilliseconds(500 << retry), ct);
            }
        }
    }

    private async Task CheckGalleryAsync(CancellationToken ct)
    {
        if (_gallery is { } target)
        {
            var gallery = await api.GetViewGalleryAsync(target.Id, ct);
            ct.ThrowIfCancellationRequested();
            if (gallery is null || gallery.Id != target.Id || gallery.OwnerProfileId != target.OwnerProfileId ||
                gallery.Kind != Domain.PersonalMedia.ViewGalleryKind.Manual)
            {
                throw new HttpRequestException("Gallery unavailable.", null, HttpStatusCode.Forbidden);
            }
        }
    }

    private static bool Retryable(Exception ex) => ex is TimeoutException or OperationCanceledException
        or HttpRequestException
    {
        StatusCode: null or HttpStatusCode.RequestTimeout or HttpStatusCode.Conflict
            or HttpStatusCode.TooManyRequests or HttpStatusCode.InternalServerError or HttpStatusCode.BadGateway
            or HttpStatusCode.ServiceUnavailable or HttpStatusCode.GatewayTimeout
    };

    private static void Validate(ViewTransferDto session, Entry entry)
    {
        if (session.Id == Guid.Empty || (entry.SessionId.HasValue && entry.SessionId != session.Id)
            || session.Offset < 0 || session.Offset > entry.File.Size
            || (session.Complete && (session.Offset != entry.File.Size || session.Result is null || session.Sha256 != entry.Digest)))
        {
            throw new IOException("Invalid upload session.");
        }
    }

    private static async Task<string> FingerprintAsync(Pick pick, Entry entry, CancellationToken ct)
    {
        if (pick.Handles is { } handles)
        {
            return await handles.InvokeAsync<string>("fingerprint", ct, entry.Index);
        }

        await using var stream = entry.File.OpenReadStream(MaxFileBytes, ct);
        return Convert.ToHexStringLower(await SHA256.HashDataAsync(stream, ct));
    }

    private async Task<ViewTransferDto> SendChunksAsync(Pick pick, Entry entry, ViewTransferDto session, CancellationToken ct)
    {
        var bytes = ArrayPool<byte>.Shared.Rent(ChunkBytes);
        try
        {
            await using var stream = pick.Handles is null ? entry.File.OpenReadStream(MaxFileBytes, ct) : null;
            if (stream is not null)
            {
                for (var skip = session.Offset; skip > 0;)
                {
                    var count = (int)Math.Min(skip, ChunkBytes);
                    await stream.ReadExactlyAsync(bytes.AsMemory(0, count), ct);
                    skip -= count;
                }
            }

            while (session.Offset < entry.File.Size)
            {
                var count = (int)Math.Min(ChunkBytes, entry.File.Size - session.Offset);
                var chunk = bytes.AsMemory(0, count);
                if (stream is not null)
                {
                    await stream.ReadExactlyAsync(chunk, ct);
                }
                else
                {
                    await using var handle = await pick.Handles!.InvokeAsync<IJSStreamReference>("slice", ct, entry.Index, session.Offset, count);
                    await using var slice = await handle.OpenReadStreamAsync(count, ct);
                    await slice.ReadExactlyAsync(chunk, ct);
                }
                ct.ThrowIfCancellationRequested();
                var next = await api.AppendViewTransferAsync(session.Id, session.Offset, chunk, ct);
                ct.ThrowIfCancellationRequested();
                Validate(next, entry);
                if (!next.Complete && next.Offset != session.Offset + count)
                {
                    throw new IOException("Invalid acknowledged offset.");
                }
                session = next;
                entry.Offset = next.Offset;
                Progress?.Invoke();
            }
            return session;
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(bytes, clearArray: true);
        }
    }
}

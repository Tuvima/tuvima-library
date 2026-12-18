using System.Buffers;
using System.Security.Cryptography;
using System.Text.Json;
using MediaEngine.Contracts.LocalAssets;
using MediaEngine.Domain.Contracts;
using MediaEngine.Domain.Services;

namespace MediaEngine.Application.View;

/// <summary>
/// Private staging, outside every View source. The flushed file length is the acknowledged offset.
/// The caller supplies the trusted owner key, never a path from the request.
/// </summary>
public sealed class ViewTransferStagingService(TuvimaDataPaths paths, TimeProvider clock, IConfigurationLoader configuration)
{
    internal const int PieceBytes = 4 * 1024 * 1024;
    private static readonly SemaphoreSlim[] Locks = Enumerable.Range(0, 128).Select(_ => new SemaphoreSlim(1, 1)).ToArray();
    private static SemaphoreSlim Gate(Guid id) => Locks[(int)((uint)id.GetHashCode() % Locks.Length)];
    private string Root => Path.Combine(paths.Root, ".view-transfers");
    private sealed record Ticket(string Owner, ViewTransferRequest Input, ViewUploadResponseDto? Result, string? Rejection = null);
    private static readonly SemaphoreSlim Admission = new(1, 1);

    private static void EnsurePrivate(string path)
    {
        if (OperatingSystem.IsWindows())
        {
            Directory.CreateDirectory(path);
        }
        else
        {
            Directory.CreateDirectory(path, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        }
        if ((File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0)
        {
            throw new IOException("Unsafe transfer directory.");
        }
    }

    // Only pending transfers have a part. Count reservations as well as bytes written so an
    // account cannot reserve the entire drive with small first chunks of many large originals.
    private static async Task<bool> ReserveAsync(string folder, string file, string meta, Ticket ticket, CancellationToken ct)
    {
        await Admission.WaitAsync(ct);
        try
        {
            var count = 0;
            var total = ticket.Input.TotalBytes;
            foreach (var part in Directory.EnumerateFiles(folder, "*.part"))
            {
                if (++count >= 32)
                {
                    return false;
                }
                try
                {
                    var bytes = await File.ReadAllBytesAsync(Path.ChangeExtension(part, ".json"), ct);
                    total += JsonSerializer.Deserialize<Ticket>(bytes)!.Input.TotalBytes;
                }
                catch (FileNotFoundException)
                {
                    // Another transfer was cancelled or expired during enumeration.
                }
            }
            if (total > 16L * 1024 * 1024 * 1024)
            {
                return false;
            }
            await SaveAsync(meta, ticket, ct);
            File.Create(file).Dispose();
            return true;
        }
        finally
        {
            Admission.Release();
        }
    }

    internal static bool Valid(ViewTransferRequest input) =>
        input.TotalBytes is > 0 and <= 4L * 1024 * 1024 * 1024 &&
        (input.CompanionOf is null || (input.CompanionOf is { Length: 64 } parent && parent.All(char.IsAsciiHexDigitLower) && parent != input.Sha256)) &&
        input.Sha256 is { Length: 64 } hash && hash.All(char.IsAsciiHexDigitLower) &&
        !string.IsNullOrWhiteSpace(input.FileName) && input.FileName.Length <= 255 &&
        !input.FileName.Any(char.IsControl) && input.FileName.IndexOfAny(['/', '\\', ':']) < 0;

    private static async Task SaveAsync(string path, Ticket data, CancellationToken ct)
    {
        var temp = path + ".tmp";
        await File.WriteAllBytesAsync(temp, JsonSerializer.SerializeToUtf8Bytes(data), ct);
        File.Move(temp, path, true);
    }

    internal async Task<ViewOutcome<ViewTransferDto>> RunAsync(
        Guid account, string owner, Guid id, ViewTransferRequest? input, Stream? body, long offset, bool cancel,
        Func<ViewTransferRequest, Func<Stream>, Task<ViewOutcome<ViewUploadResponseDto>>>? commit,
        Func<string, Task<bool>> allowed, CancellationToken ct)
    {
        if (input is not null)
        {
            if (!Valid(input))
            {
                return ViewOutcome.BadRequest("Provide a file name, a valid size and a lowercase SHA-256 digest.");
            }
            // Reopening a dropped file on the same account resumes without retaining the browser handle.
            id = new Guid(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(new Ticket(owner, input, null))).AsSpan(0, 16));
        }

        var gate = Gate(id);
        await gate.WaitAsync(ct);
        try
        {
            EnsurePrivate(Root);
            var folder = Path.Combine(Root, account.ToString("N"));
            EnsurePrivate(folder);
            var path = Path.Combine(folder, id.ToString("N"));
            var meta = path + ".json";
            var file = path + ".part";
            Ticket ticket;
            if (File.Exists(meta))
            {
                ticket = JsonSerializer.Deserialize<Ticket>(await File.ReadAllBytesAsync(meta, ct))!;
                if (ticket.Owner != owner || (input is not null && input != ticket.Input))
                {
                    return ViewOutcome.Missing();
                }
            }
            else if (input is not null)
            {
                ticket = new(owner, input, null);
            }
            else
            {
                return ViewOutcome.Missing();
            }

            if (cancel)
            {
                if (ticket.Result is null && ticket.Rejection is null)
                {
                    File.Delete(file);
                    File.Delete(meta);
                }
                return new ViewTransferDto(id, 0, false, null);
            }

            var request = ticket.Input;
            if (!await allowed(request.FileName))
            {
                return ViewOutcome.Forbid();
            }
            if (ticket.Rejection is { } rejection)
            {
                return ViewOutcome.Unprocessable(rejection);
            }
            if (ticket.Result is not null)
            {
                return new ViewTransferDto(id, request.TotalBytes, true, ticket.Result, request.Sha256);
            }

            var length = File.Exists(file) ? new FileInfo(file).Length : 0;
            if (input is not null || body is not null)
            {
                if (!FreeSpaceCheck.Check([request.TotalBytes - length], Root).Fits)
                {
                    return ViewOutcome.Problem(507, "Storage full", "Free up space on the server before resuming.");
                }
                if (!File.Exists(file) && !await ReserveAsync(folder, file, meta, ticket, ct))
                {
                    return ViewOutcome.Problem(429, "Too many uploads", "Finish or cancel another transfer first.");
                }
            }

            if (body is not null)
            {
                var buffer = ArrayPool<byte>.Shared.Rent(PieceBytes + 1);
                try
                {
                    var count = await body.ReadAtLeastAsync(buffer.AsMemory(0, PieceBytes + 1), PieceBytes + 1, false, ct);
                    if (count is 0 or > PieceBytes || offset < 0 || offset > request.TotalBytes - count)
                    {
                        return ViewOutcome.BadRequest("Invalid upload chunk.");
                    }
                    if (offset > length || (offset < length && offset + count > length))
                    {
                        return ViewOutcome.Conflict("Read the confirmed offset before continuing.");
                    }

                    await using var stream = new FileStream(file, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None, 65536, true);
                    stream.Position = offset;
                    if (offset < length)
                    {
                        var prior = new byte[count];
                        await stream.ReadExactlyAsync(prior, ct);
                        if (!prior.AsSpan().SequenceEqual(buffer.AsSpan(0, count)))
                        {
                            return ViewOutcome.Conflict("Different bytes were already accepted.");
                        }
                    }
                    else
                    {
                        await stream.WriteAsync(buffer.AsMemory(0, count), ct);
                        stream.Flush(flushToDisk: true);
                        length += count;
                    }
                }
                finally
                {
                    ArrayPool<byte>.Shared.Return(buffer, clearArray: true);
                }
            }

            if (commit is null)
            {
                return new ViewTransferDto(id, length, false, null);
            }
            if (length != request.TotalBytes)
            {
                return ViewOutcome.Conflict("Upload incomplete.");
            }
            string digest;
            await using (var source = File.OpenRead(file))
            {
                digest = Convert.ToHexStringLower(await SHA256.HashDataAsync(source, ct));
            }
            if (digest != request.Sha256)
            {
                File.Create(file).Dispose();
                return ViewOutcome.Unprocessable("The original changed. Restart this upload.");
            }

            var result = await commit(request, () => File.OpenRead(file));
            if (!result.IsOk)
            {
                if (request.CompanionOf != null && result.Kind == ViewOutcomeKind.Conflict)
                {
                    // A missing primary requires a new session. Release the staging quota.
                    File.Delete(file);
                    File.Delete(meta);
                }
                else if (result.Kind == ViewOutcomeKind.Unprocessable)
                {
                    await SaveAsync(meta, ticket with { Rejection = result.Detail ?? "Rejected." }, CancellationToken.None);
                    File.Delete(file);
                }
                return new ViewFailure(result.Kind, result.Detail, result.Title, result.Status, result.Code, result.Access);
            }
            await SaveAsync(meta, ticket with { Result = result.Value }, CancellationToken.None);
            File.Delete(file);
            return new ViewTransferDto(id, length, true, result.Value, request.Sha256);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
            return ViewOutcome.Problem(503, "Transfer unavailable", "Check server storage and try again.");
        }
        finally
        {
            gate.Release();
        }
    }

    internal async Task SweepAsync(CancellationToken ct)
    {
        if (!Directory.Exists(Root))
        {
            return;
        }
        EnsurePrivate(Root);
        var hours = configuration.LoadMaintenance().UploadAbandonHours;
        var threshold = clock.GetUtcNow().UtcDateTime.AddHours(-hours);
        var folders = Directory.EnumerateDirectories(Root)
            .Where(folder => Guid.TryParseExact(Path.GetFileName(folder), "N", out _) &&
                (File.GetAttributes(folder) & FileAttributes.ReparsePoint) == 0);
        foreach (var entry in folders.SelectMany(folder => Directory.EnumerateFiles(folder)))
        {
            ct.ThrowIfCancellationRequested();
            if (!Guid.TryParseExact(Path.GetFileName(entry).Split('.')[0], "N", out var id))
            {
                continue;
            }
            var gate = Gate(id);
            await gate.WaitAsync(ct);
            try
            {
                var path = Path.Combine(Path.GetDirectoryName(entry)!, id.ToString("N"));
                if (File.GetLastWriteTimeUtc(path + ".part") < threshold && File.GetLastWriteTimeUtc(path + ".json") < threshold)
                {
                    File.Delete(path + ".part");
                    File.Delete(path + ".json");
                    File.Delete(path + ".json.tmp");
                }
            }
            finally
            {
                gate.Release();
            }
        }
    }
}

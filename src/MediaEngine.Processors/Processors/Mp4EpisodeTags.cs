using System.Buffers.Binary;
using System.Text;

namespace MediaEngine.Processors.Processors;

/// <summary>Read a premiere hint only from the named show's pilot. Skip media bytes and unknown boxes.</summary>
internal static class Mp4EpisodeTags
{
    public static string? FirstEpisodeYear(string path, string series)
    {
        try
        {
            using var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            var tags = new Dictionary<string, string>();
            var remaining = 1024;
            if (!ReadBoxes(file, file.Length, 0, tags, ref remaining)
                || !string.Equals(tags.GetValueOrDefault("tvsh"), series, StringComparison.OrdinalIgnoreCase)
                || tags.GetValueOrDefault("©day") is not { Length: >= 4 } date
                || !int.TryParse(date.AsSpan(0, 4), out var year) || year is < 1900 or > 2100
                || date.Length > 4 && date[4] != '-')
            {
                return null;
            }

            return date[..4];
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    private static bool ReadBoxes(Stream file, long end, int depth, Dictionary<string, string> tags, ref int remaining)
    {
        Span<byte> header = stackalloc byte[16];
        while (end - file.Position >= 8 && --remaining >= 0)
        {
            var start = file.Position;
            file.ReadExactly(header[..8]);
            long size = BinaryPrimitives.ReadUInt32BigEndian(header);
            var type = Encoding.Latin1.GetString(header[4..8]);
            if (size == 1)
            {
                if (end - file.Position < 8)
                {
                    return false;
                }

                file.ReadExactly(header[..8]);
                size = BinaryPrimitives.ReadInt64BigEndian(header);
            }
            else if (size == 0)
            {
                size = end - start;
            }

            if (size < file.Position - start || size > end - start)
            {
                return false;
            }

            var next = start + size;
            if (depth < 5 && type is "moov" or "udta" or "meta" or "ilst")
            {
                if (type == "meta" && next - file.Position >= 4)
                {
                    file.Position += 4;
                }

                if (!ReadBoxes(file, next, depth + 1, tags, ref remaining))
                {
                    return false;
                }
            }
            else if (depth >= 2 && type is "tvsh" or "©day" && next - file.Position >= 16)
            {
                file.ReadExactly(header);
                var length = BinaryPrimitives.ReadUInt32BigEndian(header);
                if (header[4..8].SequenceEqual("data"u8) && length is > 16 and <= 1040 && length - 16 <= next - file.Position
                    && BinaryPrimitives.ReadUInt32BigEndian(header[8..]) == 1)
                {
                    var bytes = new byte[length - 16];
                    file.ReadExactly(bytes);
                    if (!tags.TryAdd(type, Encoding.UTF8.GetString(bytes).Trim()))
                    {
                        return false;
                    }
                }
            }
            file.Position = next;
        }
        return remaining >= 0;
    }
}

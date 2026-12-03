using System.IO.Compression;
using System.Text.Json;

namespace MediaEngine.Application.Backups;

internal static class ZipArchiveJson
{
    public static JsonDocument Parse(ZipArchiveEntry entry)
    {
        using var stream = entry.Open();
        return JsonDocument.Parse(stream);
    }
}

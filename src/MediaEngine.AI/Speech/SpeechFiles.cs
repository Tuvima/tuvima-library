using System.Formats.Tar;
using System.Security.Cryptography;
using ICSharpCode.SharpZipLib.BZip2;

namespace MediaEngine.AI.Speech;

internal static class SpeechFiles
{
    // Only these five members of the pinned k2-fsa archive are needed by the recognizer.
    private static readonly Dictionary<string, string> Files = new(StringComparer.Ordinal)
    {
        ["encoder.int8.onnx"] = "D3B34B1C10A55F1346D8D7D9AB20E162ECDA65DC128C3EB46CC80580D5E126EC",
        ["encoder.int8.weights"] = "20AE5418D9D0A91E0EBE711D1C308DC01B63995AA7E46DA42AB2B4E53106E98F",
        ["decoder.int8.onnx"] = "0222A86147299D4DEE90EDF95B6D13827EDB42AD8B7C9CF0B2582F030937C0B5",
        ["joiner.int8.onnx"] = "CBD02F3696E9944970111FB439D9C3FD365A80374565F13F2B9C7007D253FC98",
        ["tokens.txt"] = "D58544679EA4BC6AC563D1F545EB7D474BD6CFA467F0A6E2C1DC1C7D37E3C35D",
    };

    private static void Verify(string folder)
    {
        if (new DirectoryInfo(folder).LinkTarget != null)
        {
            throw new InvalidDataException("Invalid speech model directory.");
        }
        foreach (var (name, hash) in Files)
        {
            var file = new FileInfo(Path.Combine(folder, name));
            if (!file.Exists || file.LinkTarget != null)
            {
                throw new InvalidDataException("Incomplete Parakeet model.");
            }
            using var stream = file.OpenRead();
            if (Convert.ToHexString(SHA256.HashData(stream)) != hash)
            {
                throw new InvalidDataException("Parakeet model checksum mismatch.");
            }
        }
    }

    internal static void RemoveCache(string archive)
    {
        var folder = archive + ".unpacked";
        if (Directory.Exists(folder) && new DirectoryInfo(folder).LinkTarget == null)
        {
            foreach (var name in Files.Keys)
            {
                File.Delete(Path.Combine(folder, name));
            }
            if (!Directory.EnumerateFileSystemEntries(folder).Any())
            {
                Directory.Delete(folder);
            }
        }
    }

    internal static async Task<string> PrepareAsync(string archive, CancellationToken ct)
    {
        var folder = archive + ".unpacked";
        if (Directory.Exists(folder))
        {
            Verify(folder);
            return folder;
        }

        var staging = folder + "." + Guid.NewGuid().ToString("N");
        Directory.CreateDirectory(staging);
        try
        {
            using var file = File.OpenRead(archive);
            using var decompressed = new BZip2InputStream(new BufferedStream(file, 128 * 1024));
            using var tar = new TarReader(decompressed);
            while (tar.GetNextEntry() is { } entry)
            {
                ct.ThrowIfCancellationRequested();
                var name = Path.GetFileName(entry.Name);
                if (!Files.ContainsKey(name) || entry.DataStream == null || entry.Length > 650_000_000)
                {
                    continue;
                }
                await using var target = new FileStream(Path.Combine(staging, name), FileMode.CreateNew, FileAccess.Write);
                await entry.DataStream.CopyToAsync(target, ct).ConfigureAwait(false);
            }
            Verify(staging);
            try
            {
                Directory.Move(staging, folder);
            }
            catch (IOException) when (Directory.Exists(folder))
            {
                // Another Library instance finished the same verified download.
                Verify(folder);
            }
            return folder;
        }
        finally
        {
            if (Directory.Exists(staging))
            {
                Directory.Delete(staging, recursive: true);
            }
        }
    }

    // FFmpeg includes optional LIST metadata. Reject compressed, stereo and non-16 kHz audio.
    internal static float[] ReadPcm(string path)
    {
        using var input = new BinaryReader(File.OpenRead(path));
        var stream = input.BaseStream;
        if (input.ReadUInt32() != 0x46464952 || stream.Length > 16_000 * 2 * 180 + 65536)
        {
            throw new InvalidDataException("Expected a short RIFF excerpt.");
        }
        input.ReadUInt32();
        if (input.ReadUInt32() != 0x45564157)
        {
            throw new InvalidDataException("Expected a WAV excerpt.");
        }
        var pcm = false;
        while (stream.Position + 8 <= stream.Length)
        {
            var kind = input.ReadUInt32();
            var size = input.ReadUInt32();
            var end = stream.Position + size;
            if (end > stream.Length)
            {
                break;
            }
            if (kind == 0x20746D66 && size >= 16)
            {
                pcm = input.ReadUInt16() == 1 && input.ReadUInt16() == 1 && input.ReadUInt32() == 16000
                    && input.ReadUInt32() == 32000 && input.ReadUInt16() == 2 && input.ReadUInt16() == 16;
            }
            if (kind == 0x61746164 && pcm && size % 2 == 0)
            {
                var samples = new float[size / 2];
                for (var i = 0; i < samples.Length; i++)
                {
                    samples[i] = input.ReadInt16() / 32768f;
                }
                return samples;
            }
            stream.Position = end + (size & 1);
        }
        throw new InvalidDataException("Expected mono 16 kHz PCM.");
    }
}

using SkiaSharp;

namespace MediaEngine.Api.DevSupport;

/// <summary>Offline, synthetic images for exercising dense Places stories, not real location evidence.</summary>
public static class ViewDensityFixtures
{
    public sealed record Sample(string FileName, string City, string LocationName, double Latitude,
        double Longitude, DateTimeOffset CapturedAt, int Number, int Width, int Height);

    public static IReadOnlyList<Sample> Create()
    {
        var samples = new List<Sample>();
        foreach (var place in new[]
        {
            (City: "Seattle", Name: "Seattle, United States", Lat: 47.6062, Lon: -122.3321, Count: 180),
            (City: "Tokyo", Name: "Tokyo, Japan", Lat: 35.6595, Lon: 139.7005, Count: 72),
            (City: "Paris", Name: "Paris, France", Lat: 48.8584, Lon: 2.2945, Count: 36),
            (City: "Chicago", Name: "Chicago, United States", Lat: 41.8781, Lon: -87.6298, Count: 72)
        })
        {
            for (var i = 0; i < place.Count; i++)
            {
                // Most images share one day; the rest exercise month/year headings and sparse dates.
                var date = i < place.Count * 2 / 3
                    ? new DateTimeOffset(2026, 9, 20, 8, 0, 0, TimeSpan.Zero).AddMinutes(i * 3)
                    : new DateTimeOffset(2020 + i % 7, 1 + i % 9, 1 + i % 27, 12, i % 60, 0, TimeSpan.Zero);
                var (width, height) = (i % 4) switch { 0 => (480, 720), 1 => (720, 480), 2 => (600, 600), _ => (960, 400) };
                var location = Location(place.City, i);
                // Small deterministic offsets model separate captures within a neighborhood.
                // Keep the original image bytes/names stable: existing fixture uploads deduplicate
                // and the harness updates their location overrides instead of adding replacements.
                var latitude = location.Latitude + ((i * 7 % 19) - 9) * 0.00025;
                var longitude = location.Longitude + ((i * 11 % 23) - 11) * 0.00025;
                samples.Add(new($"density-v1-{place.City.ToLowerInvariant()}-{i + 1:D3}.png",
                    place.City, location.Name, latitude, longitude, date, i + 1, width, height));
            }
        }
        return samples;
    }

    private static (string Name, double Latitude, double Longitude) Location(string series, int index) => series switch
    {
        "Seattle" when index < 120 => ("Seattle, United States", 47.6062, -122.3321),
        "Seattle" => ((index - 120) / 12) switch
        {
            0 => ("Bellevue, United States", 47.6101, -122.2015),
            1 => ("Tacoma, United States", 47.2529, -122.4443),
            2 => ("Redmond, United States", 47.6740, -122.1215),
            3 => ("Everett, United States", 47.9790, -122.2021),
            _ => ("Bainbridge Island, United States", 47.6253, -122.5210)
        },
        "Tokyo" when index < 48 => ("Tokyo, Japan", 35.6595, 139.7005),
        "Tokyo" when index < 60 => ("Yokohama, Japan", 35.4437, 139.6380),
        "Tokyo" => ("Kamakura, Japan", 35.3192, 139.5467),
        "Paris" when index < 12 => ("Paris, France", 48.8584, 2.2945),
        "Paris" when index < 18 => ("Versailles, France", 48.8049, 2.1204),
        "Paris" when index < 24 => ("Rouen, France", 49.4432, 1.0993),
        "Paris" when index < 30 => ("Lyon, France", 45.7640, 4.8357),
        "Paris" => ("Marseille, France", 43.2965, 5.3698),
        "Chicago" when index < 48 => ("Chicago, United States", 41.8781, -87.6298),
        "Chicago" => ("Naperville, United States", 41.7508, -88.1535),
        _ => throw new ArgumentOutOfRangeException(nameof(series))
    };

    // The original 80 dense photos remain unchanged. Additional visits cover a leap day and repeat across sites.
    public static IEnumerable<(Sample Sample, int[] People)> Timeline()
    {
        var sites = Create();
        for (var n = 0; n < 920; n++)
        {
            var site = sites[n * 37 % sites.Count];
            var date = new DateTimeOffset(2016, 1, 1, 10, 0, 0, TimeSpan.Zero)
                .AddMonths(n * 17 % 132).AddDays(n % 27).AddMinutes(n);
            if (n == 0)
            {
                date = new DateTimeOffset(2024, 2, 29, 14, 0, 0, TimeSpan.Zero);
            }

            int[] people = n % 11 == 0 ? [] : Enumerable.Range(0, 1 + n % 3)
                .Select(k => (n + k * 7 + n / 16) % 16).ToArray();
            yield return (site with
            {
                FileName = $"capture-{n:D4}.jpg",
                CapturedAt = date,
                Number = n + 1,
                Width = 800,
                Height = 480
            }, people);
        }
    }

    // Original generated contact sheet of sixteen fictional adults, embedded in development builds only.
    private static readonly Lazy<SKImage> Portraits = new(() =>
    {
        using var input = typeof(ViewDensityFixtures).Assembly.GetManifestResourceStream("fictional-portraits.png")!;
        return SKImage.FromEncodedData(input);
    });

    public static byte[] Photograph(Sample sample, int[] people)
    {
        using var surface = SKSurface.Create(new SKImageInfo(sample.Width, sample.Height));
        var canvas = surface.Canvas;
        using var scene = SKImage.FromEncodedData(Render(sample));
        canvas.DrawImage(scene, 0, 0, new SKSamplingOptions(SKFilterMode.Linear));
        var sheet = Portraits.Value;
        float width = sheet.Width / 4f, height = sheet.Height / 4f;
        float size = Math.Min(360 - sample.Number % 72, 740 / Math.Max(1, people.Length));
        for (var i = 0; i < people.Length; i++)
        {
            var x = people[i] % 4 * width;
            var y = people[i] / 4 * height;
            var left = (sample.Width - size * people.Length) / 2 + i * size;
            var top = (sample.Height - size) / 2 + sample.Number % 35;
            canvas.DrawImage(sheet, SKRect.Create(x + 3, y + 3, width - 6, height - 6),
                SKRect.Create(left, top, size, size), new SKSamplingOptions(SKFilterMode.Linear));
        }
        using var image = surface.Snapshot();
        using var jpeg = image.Encode(SKEncodedImageFormat.Jpeg, 85);
        return WithExif(jpeg.ToArray(), sample);
    }

    // Minimal little-endian TIFF inside a JPEG APP1 segment. Offsets start at the TIFF signature.
    private static byte[] WithExif(byte[] jpeg, Sample sample)
    {
        using var data = new MemoryStream();
        using var writer = new BinaryWriter(data);
        void Entry(ushort tag, ushort type, int count, int value)
        {
            writer.Write(tag); writer.Write(type); writer.Write(count); writer.Write(value);
        }
        void Coordinate(double coordinate)
        {
            var d = Math.Abs(coordinate);
            var minutes = (d - Math.Floor(d)) * 60;
            writer.Write((int)d); writer.Write(1);
            writer.Write((int)minutes); writer.Write(1);
            writer.Write((int)Math.Round((minutes - Math.Floor(minutes)) * 60000000)); writer.Write(1000000);
        }
        writer.Write("II"u8); writer.Write((ushort)42); writer.Write(8);
        writer.Write((ushort)2);
        Entry(0x8769, 4, 1, 38); Entry(0x8825, 4, 1, 56); writer.Write(0);
        writer.Write((ushort)1);
        Entry(0x9003, 2, 20, 110); writer.Write(0);
        writer.Write((ushort)4);
        Entry(1, 2, 2, sample.Latitude < 0 ? 'S' : 'N'); Entry(2, 5, 3, 130);
        Entry(3, 2, 2, sample.Longitude < 0 ? 'W' : 'E'); Entry(4, 5, 3, 154); writer.Write(0);
        writer.Write(System.Text.Encoding.ASCII.GetBytes(sample.CapturedAt.ToString("yyyy:MM:dd HH:mm:ss", System.Globalization.CultureInfo.InvariantCulture)));
        writer.Write((byte)0);
        Coordinate(sample.Latitude); Coordinate(sample.Longitude);
        int length = (int)data.Length + 8;
        return [0xff, 0xd8, 0xff, 0xe1, (byte)(length >> 8), (byte)length, .. "Exif"u8, 0, 0, .. data.ToArray(), .. jpeg.AsSpan(2)];
    }

    public static byte[] Render(Sample sample)
    {
        using var bitmap = new SKBitmap(sample.Width, sample.Height);
        using var canvas = new SKCanvas(bitmap);
        canvas.Clear(new SKColor((byte)(30 + sample.Number * 17 % 100), 30, (byte)(65 + sample.Number * 29 % 150)));
        using var paint = new SKPaint { IsAntialias = true, Color = new SKColor(160, 110, 245) };
        // A varying geometric skyline keeps neighboring thumbnails easy to distinguish.
        for (var column = 0; column < 12; column++)
        {
            var height = 40 + (sample.Number * 31 + column * 47) % (sample.Height / 2);
            canvas.DrawRect(column * sample.Width / 12f, sample.Height - height,
                sample.Width / 12f - 5, height, paint);
        }
        paint.Color = SKColors.White;
        // Skia can return a default face with zero glyphs on Linux, leaving the fixture blank.
        using var fallback = SKTypeface.Default.GlyphCount == 0 ? SKTypeface.FromFamilyName("Arial") : null;
        using var font = new SKFont(fallback ?? SKTypeface.Default, 26);
        canvas.DrawText("SYNTHETIC TEST IMAGE", 24, 48, SKTextAlign.Left, font, paint);
        canvas.DrawText($"{sample.City} / {sample.Number:D3}", 24, 90, SKTextAlign.Left, font, paint);
        canvas.DrawText(sample.CapturedAt.ToString("yyyy-MM-dd"), 24, 130, SKTextAlign.Left, font, paint);
        using var image = SKImage.FromBitmap(bitmap);
        using var data = image.Encode(SKEncodedImageFormat.Png, 100);
        return data.ToArray();
    }
}

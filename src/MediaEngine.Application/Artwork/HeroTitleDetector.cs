using Microsoft.ML.OnnxRuntime;
using Microsoft.ML.OnnxRuntime.Tensors;
using SkiaSharp;

namespace MediaEngine.Application.Artwork;

// All rectangles are fractions of the uncropped image. The model segments text,
// it neither recognizes strings nor makes a language assumption.
internal static class HeroTitleDetector
{
    internal readonly record struct Region(double X, double Y, double Width, double Height, double Confidence)
    {
        public double CenterX => X + Width / 2;
        public double CenterY => Y + Height / 2;
    }

    internal static byte[] TextMap(InferenceSession session, SKBitmap bitmap, int width, int height, out byte[] pixels)
    {
        int size = width * height;
        using var image = bitmap.Resize(new SKImageInfo(width, height, SKColorType.Bgra8888, SKAlphaType.Opaque), SKSamplingOptions.Default);
        pixels = image.Bytes;
        var input = new DenseTensor<float>(new[] { 1, 3, height, width });
        ReadOnlySpan<float> mean = [.485f, .456f, .406f];
        ReadOnlySpan<float> scale = [.229f, .224f, .225f];
        for (int c = 0; c < 3; c++)
        {
            for (int j = 0; j < size; j++)
            {
                input.Buffer.Span[c * size + j] = (pixels[j * 4 + c] / 255f - mean[c]) / scale[c];
            }
        }
        using var result = session.Run([NamedOnnxValue.CreateFromTensor(session.InputMetadata.Keys.First(), input)]);
        var map = result.First().AsTensor<float>().Select(x => (byte)Math.Clamp(x * 255, 0, 255)).ToArray();
        return map.Length == size ? map : throw new InvalidDataException("Unexpected title map dimensions.");
    }

    internal static List<Region> Regions(byte[] map, int width, int height)
    {
        var result = new List<Region>();
        var stack = new int[map.Length];
        for (int i = 0; i < map.Length; i++)
        {
            if (map[i] < 55) continue;
            int left = width, right = 0, top = height, bottom = 0, sum = 0, count = 0;
            Visit(i);
            for (int k = 0; k < count; k++)
            {
                int j = stack[k], x = j % width, y = j / width;
                left = Math.Min(left, x);
                right = Math.Max(right, x);
                top = Math.Min(top, y);
                bottom = Math.Max(bottom, y);
                if (x > 0) Visit(j - 1);
                if (x < width - 1) Visit(j + 1);
                if (y > 0) Visit(j - width);
                if (y < height - 1) Visit(j + width);
            }

            void Visit(int j)
            {
                if (map[j] < 55) return;
                sum += map[j];
                map[j] = 0;
                stack[count++] = j;
            }

            double w = (right - left + 1d) / width, h = (bottom - top + 1d) / height;
            if (w >= .035 && h >= .014 && sum >= count * 115)
                result.Add(new((double)left / width, (double)top / height, w, h, sum / (count * 255d)));
        }
        return result.OrderByDescending(r => r.Width * r.Height).Take(32).ToList();
    }

    // Stroke colours tend to recur across a word. Measure this on the same
    // raster as the fine text map, counting only pixels on horizontal transitions.
    // A group of faces can score highly as text yet have little ink in common.
    internal const int FineWidth = 640, FineHeight = 352;

    private static (double Density, double Coverage, double Purity) Ink(byte[] pixels, Region r)
    {
        int left = Math.Max(2, (int)Math.Round(r.X * FineWidth));
        int right = Math.Min(FineWidth - 2, (int)Math.Round((r.X + r.Width) * FineWidth));
        int top = (int)Math.Round(r.Y * FineHeight), bottom = (int)Math.Round((r.Y + r.Height) * FineHeight);
        Span<int> bins = stackalloc int[512];
        bins.Clear();
        int peak = 0, edges = 0, columns = 0;
        for (int x = left; x < right; x++)
        {
            int start = edges;
            for (int y = top; y < bottom; y++)
            {
                int i = (y * FineWidth + x) * 4;
                int b = pixels[i], g = pixels[i + 1], red = pixels[i + 2];
                int Delta(int j) => Math.Abs(b - pixels[j]) + Math.Abs(g - pixels[j + 1]) + Math.Abs(red - pixels[j + 2]);
                if (Math.Max(Delta(i - 8), Delta(i + 8)) < 160) continue;
                edges++;
                peak = Math.Max(peak, ++bins[(b >> 5) * 64 + (g >> 5) * 8 + (red >> 5)]);
            }
            if (edges != start) columns++;
        }
        return edges == 0 ? default : ((double)edges / ((right - left) * (bottom - top)),
            (double)columns / (right - left), (double)peak / edges);
    }

    internal static Region? Choose(List<Region> fine, List<Region> coarse, Region? logo, byte[] pixels)
    {
        // Short templates collide with window frames and lights much more often.
        if (logo is { } shape && shape.Confidence >= (shape.Width < .28 ? .81 : .70)) return shape;

        Region? best = null;
        double bestScore = 0;
        foreach (var (scale, other) in new[] { (fine, coarse), (coarse, fine) })
        {
            foreach (var r in scale)
            {
                double w = r.Width, h = r.Height;
                if (w < .09 || h < .018 || r.Confidence < .89) continue;
                if (logo is { Confidence: >= .60 } match &&
                    Math.Abs(r.CenterX - match.CenterX) < match.Width * .38 &&
                    Math.Abs(r.CenterY - match.CenterY) < match.Height * .55 &&
                    w > match.Width * .4 && w < match.Width * 1.4) return match;

                bool repeat = other.Any(q => Math.Abs(q.CenterX - r.CenterX) < .08 &&
                    Math.Abs(q.CenterY - r.CenterY) < h * .55 && Math.Abs(q.Width - w) < w * .32);
                var (density, coverage, purity) = Ink(pixels, r);
                // Reject dense information boards, isolated noise and low-contrast scene objects.
                if (fine.Count + coarse.Count > 15) continue;
                bool headline = w >= .38 && (repeat || purity >= .30);
                if (!headline && density < .12 && purity < .28) continue;
                if (h > .19 && !headline && (!repeat || purity < .16) && purity < .32) continue;
                if (w < .2 && !repeat && (density * purity < .15 && h < .04 || density < .40 && purity < .30)) continue;
                if (h < .045 && w < .115 && fine.Count + coarse.Count <= 2) continue;
                if (h < .035 && w < .145 && density < .65) continue;
                if (h < .065 && w > h * 6 && density < .45 && purity < .30 && !headline) continue;
                bool small = w < .145;
                bool distinctive = density * purity >= .095 || purity >= .30 || (density >= .48 && h >= .04);
                bool broad = headline || (w >= .28 && repeat && density >= .18 && (h >= .08 || purity >= .24)) ||
                    (w >= .28 && coverage >= .55 && (purity >= .24 || density >= .45));
                bool compact = repeat && (density * purity >= .25 || (h >= .05 && density >= .50));
                bool vertical = h >= .3 && purity >= .28;
                if (small ? !(compact || vertical) : !(broad || (distinctive && coverage >= .60))) continue;

                var score = w * Math.Min(h, .16) * r.Confidence;
                if (score <= bestScore) continue;
                bestScore = score;
                best = r;
            }
        }
        return best is { Height: < .055 } line ? PreferHeadline(line, fine) : best;
    }

    // A thin promotional caption can score better than the title itself.
    // Look for a larger word, including lettering split by a foreground object.
    private static Region PreferHeadline(Region line, List<Region> words)
    {
        var chosen = line;
        double area = line.Width * line.Height;
        foreach (var word in words)
        {
            if (word.Confidence < .92 || word.Width < .12) continue;
            var candidate = word;
            foreach (var next in words)
            {
                if (next.Confidence < .92 || next.Width < .12 || next.X < word.X + word.Width ||
                    next.X > word.X + word.Width + .18 || Math.Abs(next.CenterY - word.CenterY) > word.Height * .4) continue;
                double top = Math.Min(word.Y, next.Y);
                candidate = new(word.X, top, next.X + next.Width - word.X,
                    Math.Max(word.Y + word.Height, next.Y + next.Height) - top, word.Confidence);
                break;
            }
            var size = candidate.Width * candidate.Height;
            // A streaming call to action often sits directly beneath a centered wordmark.
            if (line.Y > .92 && candidate.Y < line.Y && line.Y - candidate.Y < .2 &&
                Math.Abs(candidate.CenterX - line.CenterX) < .06) size *= 3;
            if (size <= area) continue;
            area = size;
            chosen = candidate;
        }
        return chosen;
    }

    // Project signed stroke boundaries into the scene. Samples are distributed
    // across the silhouette so one obscured word need not invalidate the rest.
    internal static Region? MatchLogo(SKBitmap scene, SKBitmap logo, CancellationToken ct)
    {
        const int width = 192;
        int height = Math.Clamp((int)Math.Round((double)scene.Height * width / scene.Width), 48, 192);
        using var small = scene.Resize(new SKImageInfo(width, height), new SKSamplingOptions(SKFilterMode.Linear));
        var gray = small.Pixels.Select(p => (p.Red + 2 * p.Green + p.Blue) / 4).ToArray();
        var pixels = logo.Pixels;
        int left = logo.Width, right = -1, top = logo.Height, bottom = -1;
        for (int i = 0; i < pixels.Length; i++)
        {
            if (pixels[i].Alpha < 64) continue;
            left = Math.Min(left, i % logo.Width);
            right = Math.Max(right, i % logo.Width);
            top = Math.Min(top, i / logo.Width);
            bottom = Math.Max(bottom, i / logo.Width);
        }
        if (right <= left || bottom <= top) return null;
        Region? best = null;
        var pairs = new List<(int Inside, int Outside)>();
        var sample = new (int Inside, int Outside)[96];
        var ink = new bool[width * height];
        foreach (int angle in new[] { 0, -10, 10, -20, 20 })
        {
            double c = Math.Cos(angle * Math.PI / 180), s = Math.Sin(angle * Math.PI / 180);
            for (int w = 20; w < width; w += angle == 0 ? 1 : 3)
            {
                ct.ThrowIfCancellationRequested();
                int h = (int)Math.Round(w * (bottom - top + 1d) / (right - left + 1));
                if (h < 5) continue;
                int rw = (int)Math.Ceiling(w * c + h * Math.Abs(s)), rh = (int)Math.Ceiling(h * c + w * Math.Abs(s));
                if (rw > width || rh > height) break;
                pairs.Clear();
                bool IsInk(int x, int y)
                {
                    double dx = x + .5 - rw * .5, dy = y + .5 - rh * .5;
                    double u = (dx * c + dy * s) / w + .5, v = (dy * c - dx * s) / h + .5;
                    if (u < 0 || u >= 1 || v < 0 || v >= 1) return false;
                    return pixels[(top + (int)(v * (bottom - top + 1))) * logo.Width + left + (int)(u * (right - left + 1))].Alpha >= 128;
                }

                for (int y = 0; y < rh; y++)
                    for (int x = 0; x < rw; x++)
                        ink[y * width + x] = IsInk(x, y);
                for (int y = 1; y < rh - 1; y++)
                {
                    for (int x = 1; x < rw - 1; x++)
                    {
                        int offset = y * width + x;
                        if (ink[offset - 1] != ink[offset + 1])
                            pairs.Add(ink[offset - 1] ? (offset - 1, offset + 1) : (offset + 1, offset - 1));
                        if (ink[offset - width] != ink[offset + width])
                            pairs.Add(ink[offset - width] ? (offset - width, offset + width) : (offset + width, offset - width));
                    }
                }
                if (pairs.Count < sample.Length) continue;
                // Use a coprime stride to spread early rejection votes across the whole mark.
                for (int k = 0; k < sample.Length; k++)
                    sample[k] = pairs[(k * 37 % sample.Length) * pairs.Count / sample.Length];

                for (int y = 0; y <= height - rh; y++)
                {
                    for (int x = 0; x <= width - rw; x++)
                    {
                        int origin = y * width + x, votes = 0;
                        for (int k = 0; k < sample.Length; k++)
                        {
                            int diff = gray[origin + sample[k].Inside] - gray[origin + sample[k].Outside];
                            votes += diff > 12 ? 1 : diff < -12 ? -1 : 0;
                            if ((k == 11 && Math.Abs(votes) < 5) || (k == 35 && Math.Abs(votes) < 16)) break;
                        }
                        double confidence = Math.Abs(votes) / (double)sample.Length;
                        if (confidence >= .56 && confidence > (best?.Confidence ?? 0))
                            best = new((double)x / width, (double)y / height, (double)rw / width, (double)rh / height, confidence);
                    }
                }
                if (best?.Confidence > .93) return best;
            }
        }
        return best;
    }
}

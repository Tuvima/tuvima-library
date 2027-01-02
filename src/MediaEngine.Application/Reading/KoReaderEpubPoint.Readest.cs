namespace MediaEngine.Application.Reading;

internal sealed partial record KoReaderEpubPoint
{
    internal static string? ReadestRange(Stream file, string first, string? last, string? text, CancellationToken ct)
    {
        if (last is null || string.IsNullOrEmpty(text) ||
            Exchange(file, first, true) is not { } a || Exchange(file, last, true) is not { } b)
        {
            return null;
        }
        var left = BookPoint.Match(a.Cfi);
        var right = BookPoint.Match(b.Cfi);
        file.Position = 0;
        foreach (var passage in Passages(file, ct))
        {
            if (passage.Offset(left) is int start && start < passage.StartLimit && passage.Offset(right) is int end &&
                end > start && passage.Text[start..end] == text)
            {
                return passage.Range(start, end);
            }
        }
        return null;
    }

    internal static (string First, string Last)? ReadestPointers(Stream file, string cfi)
    {
        if (cfi.Length > 2048 || !cfi.EndsWith(')') || cfi[..^1].Split(',') is not [var path, var from, var to] ||
            Exchange(file, path + from + ")", false) is not { } a ||
            Exchange(file, path + to + ")", false) is not { } b)
        {
            return null;
        }
        return (a.XPointer, b.XPointer);
    }
}

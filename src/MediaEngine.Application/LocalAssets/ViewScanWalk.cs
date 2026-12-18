using System.IO.Enumeration;
using System.Text;
using MediaEngine.Storage.Contracts;
using static MediaEngine.Application.LocalAssets.ViewLibraryService;

namespace MediaEngine.Application.LocalAssets;

/// <summary>
/// Pull one complete stem at a time. A directory sorts at its path plus a separator, so walking it
/// at that point preserves the compound-key order of a whole-tree sort. On a case-sensitive disk,
/// directories differing only by case are read together to preserve case-insensitive pairing.
/// </summary>
internal sealed class ViewScanWalk(
    bool recursive,
    Action<Exception> reportFailure,
    int runSize = 8192,
    Func<string, IEnumerable<(string Path, FileAttributes Attributes)>>? enumerate = null)
{
    public int FilesSeen { get; private set; }
    public int IncompleteDirectories { get; private set; }

    public IEnumerable<AssetGroup> Read(string root, CancellationToken ct)
    {
        var stack = new Stack<IEnumerator<List<Entry>>>();
        stack.Push(ReadDirectory([root], ct).GetEnumerator());
        try
        {
            while (stack.TryPeek(out var directory))
            {
                ct.ThrowIfCancellationRequested();
                if (!directory.MoveNext())
                {
                    stack.Pop().Dispose();
                    continue;
                }

                var entries = directory.Current;
                if (entries[0].Directory)
                {
                    stack.Push(ReadDirectory(entries.Select(e => e.Path), ct).GetEnumerator());
                    continue;
                }

                FilesSeen += entries.Count;
                if (entries.Count == 1)
                {
                    var candidate = TryCreateCandidate(entries[0].Path)!;
                    if (candidate.Extension is not (".xmp" or ".aae") && CompanionParent(candidate.Path) is null)
                    {
                        yield return new AssetGroup(candidate, [new AssetMember(candidate, LocalAssetFileRoles.Primary)]);
                    }
                    continue;
                }

                foreach (var group in BuildGroups(entries.Select(e => TryCreateCandidate(e.Path)!).ToList()))
                {
                    yield return group;
                }
            }
        }
        finally
        {
            foreach (var directory in stack)
            {
                directory.Dispose();
            }
        }
    }

    private static IEnumerable<(string Path, FileAttributes Attributes)> Enumerate(string path) =>
        new FileSystemEnumerable<(string, FileAttributes)>(path,
            (ref FileSystemEntry entry) => (entry.ToFullPath(), entry.Attributes),
            new EnumerationOptions { IgnoreInaccessible = false, AttributesToSkip = FileAttributes.ReparsePoint });

    private IEnumerable<List<Entry>> ReadDirectory(IEnumerable<string> roots, CancellationToken ct)
    {
        using var sorter = new EntrySorter(runSize);
        try
        {
            foreach (var root in roots)
            {
                ct.ThrowIfCancellationRequested();
                if ((File.GetAttributes(root) & FileAttributes.ReparsePoint) != 0)
                {
                    throw new IOException("View cannot scan a linked directory.");
                }

                foreach (var (path, attributes) in enumerate?.Invoke(root) ?? Enumerate(root))
                {
                    ct.ThrowIfCancellationRequested();
                    if ((attributes & FileAttributes.ReparsePoint) != 0
                        || ViewStorageService.IsInsideStagingFolder(path))
                    {
                        continue;
                    }

                    if ((attributes & FileAttributes.Directory) != 0)
                    {
                        if (recursive)
                        {
                            sorter.Add(new Entry(path, true), ct);
                        }
                    }
                    else if (IsSupportedExtension(Path.GetExtension(path)))
                    {
                        sorter.Add(new Entry(path, false), ct);
                    }
                }
            }
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            // Never index a partial directory: a companion could have been in its unread tail.
            IncompleteDirectories++;
            reportFailure(exception);
            yield break;
        }

        List<Entry> stem = [];
        foreach (var entry in sorter.Sorted(ct))
        {
            if (stem.Count != 0 && !StringComparer.OrdinalIgnoreCase.Equals(stem[0].Key, entry.Key))
            {
                yield return stem;
                stem = [];
            }
            stem.Add(entry);
        }
        if (stem.Count != 0)
        {
            yield return stem;
        }
    }

    private sealed record Entry(string Path, bool Directory)
    {
        public string Key { get; } = Directory
            ? Path + System.IO.Path.DirectorySeparatorChar
            : CompoundKey(Path);
    }

    /// <summary>
    /// Sorted runs contain paths only. Delete-on-close also covers cancellation and early disposal.
    /// Keep equal keys stable across runs by using the run index as the secondary priority.
    /// </summary>
    private sealed class EntrySorter(int capacity) : IDisposable
    {
        private readonly List<Entry> _buffer = [];
        private const int FanIn = 32;
        private readonly List<BinaryReader> _runs = [];

        public void Add(Entry entry, CancellationToken ct)
        {
            if (_buffer.Count == capacity)
            {
                Spill(ct);
            }
            _buffer.Add(entry);
        }

        private void Spill(CancellationToken ct)
        {
            if (_runs.Count == FanIn)
            {
                var merged = WriteRun(Merge(ct), ct);
                DisposeRuns();
                _runs.Add(merged);
            }
            _runs.Add(WriteRun(_buffer.OrderBy(e => e.Key, StringComparer.OrdinalIgnoreCase), ct));
            _buffer.Clear();
        }

        private static BinaryReader WriteRun(IEnumerable<Entry> sorted, CancellationToken ct)
        {
            var options = new FileStreamOptions
            {
                Mode = FileMode.CreateNew,
                Access = FileAccess.ReadWrite,
                Share = FileShare.None,
                Options = FileOptions.DeleteOnClose | FileOptions.SequentialScan,
            };
            if (!OperatingSystem.IsWindows())
            {
                options.UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite;
            }

            var stream = new FileStream(Path.Combine(Path.GetTempPath(), Path.GetRandomFileName()), options);
            try
            {
                using var writer = new BinaryWriter(stream, Encoding.UTF8, leaveOpen: true);
                foreach (var entry in sorted)
                {
                    ct.ThrowIfCancellationRequested();
                    writer.Write(entry.Path);
                    writer.Write(entry.Directory);
                }
                writer.Flush();
                stream.Position = 0;
                return new BinaryReader(stream);
            }
            catch
            {
                stream.Dispose();
                throw;
            }
        }

        public IEnumerable<Entry> Sorted(CancellationToken ct)
        {
            if (_runs.Count == 0)
            {
                return _buffer.OrderBy(e => e.Key, StringComparer.OrdinalIgnoreCase);
            }

            if (_buffer.Count != 0)
            {
                Spill(ct);
            }
            return Merge(ct);
        }

        private IEnumerable<Entry> Merge(CancellationToken ct)
        {
            var queue = new PriorityQueue<Entry, (string Key, int Run)>(
                Comparer<(string Key, int Run)>.Create((left, right) =>
                {
                    var order = StringComparer.OrdinalIgnoreCase.Compare(left.Key, right.Key);
                    return order != 0 ? order : left.Run.CompareTo(right.Run);
                }));

            for (var index = 0; index < _runs.Count; index++)
            {
                ReadNext(index);
            }
            while (queue.TryDequeue(out var entry, out var priority))
            {
                ct.ThrowIfCancellationRequested();
                yield return entry;
                ReadNext(priority.Run);
            }

            void ReadNext(int index)
            {
                var reader = _runs[index];
                if (reader.BaseStream.Position < reader.BaseStream.Length)
                {
                    var next = new Entry(reader.ReadString(), reader.ReadBoolean());
                    queue.Enqueue(next, (next.Key, index));
                }
            }
        }

        public void Dispose() => DisposeRuns();

        private void DisposeRuns()
        {
            foreach (var run in _runs)
            {
                run.Dispose();
            }
            _runs.Clear();
        }
    }
}

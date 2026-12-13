using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;

namespace NeeView.EnhanceFilters
{
    /// <summary>
    /// An effect file found by <see cref="FilterLibrary"/>.
    /// </summary>
    public sealed class FilterEntry
    {
        private readonly object _lock = new();
        private FilterEffect? _effect;
        private string? _error;
        private volatile bool _loaded;

        /// <summary>
        /// An entry whose effect is already known: parsed, or failed with <paramref name="error"/>.
        /// </summary>
        public FilterEntry(string id, string path, string root, DateTime lastWriteTime, long length, FilterEffect? effect, string? error)
        {
            Id = id;
            Path = path;
            Root = root;
            LastWriteTime = lastWriteTime;
            Length = length;
            Description = effect?.Description;
            _effect = effect;
            _error = error;
            _loaded = true;
        }

        /// <summary>
        /// An entry known from its file header only: the whole file is parsed on the first use of <see cref="Effect"/>.
        /// </summary>
        public FilterEntry(string id, string path, string root, DateTime lastWriteTime, long length, FilterHeader header)
        {
            Id = id;
            Path = path;
            Root = root;
            LastWriteTime = lastWriteTime;
            Length = length;
            Description = header.Description;
        }

        /// <summary>Path relative to its folder, without extension, with '/' separators (e.g. "Anime4K/Anime4K_Upscale_CNN_x2_M").</summary>
        public string Id { get; }

        public string Path { get; }

        /// <summary>The folder the effect was found in.</summary>
        public string Root { get; }

        public DateTime LastWriteTime { get; }
        public long Length { get; }

        /// <summary>//!DESC of the file, or null.</summary>
        public string? Description { get; }

        /// <summary>
        /// The parsed effect, or null when the file has an error. The file is parsed on first use.
        /// </summary>
        public FilterEffect? Effect
        {
            get
            {
                Load();
                return _effect;
            }
        }

        /// <summary>
        /// Error of the file found so far, or null. Before <see cref="Effect"/> is first used, only the header has been checked.
        /// </summary>
        public string? Error => Volatile.Read(ref _error);

        /// <summary>True once the whole file has been parsed (or failed).</summary>
        public bool IsLoaded => _loaded;

        public string DisplayName => Description ?? System.IO.Path.GetFileNameWithoutExtension(Path);

        private void Load()
        {
            if (_loaded) return;
            lock (_lock)
            {
                if (_loaded) return;
                try
                {
                    _effect = FilterParser.ParseFile(Path);
                }
                catch (FilterException ex)
                {
                    Volatile.Write(ref _error, ex.Message);
                }
                catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException)
                {
                    Volatile.Write(ref _error, ex.Message);
                }
                _loaded = true;
            }
        }
    }

    /// <summary>
    /// Finds effect files (*.hlsl) in a list of folders.
    /// </summary>
    /// <remarks>
    /// Folders are given in priority order: an effect in a later folder overrides one with the same
    /// ID in an earlier folder (bundled folder first, user folder last). A scan reads only the file
    /// headers; an effect is parsed when it is first used (<see cref="FilterEntry.Effect"/>). Files whose
    /// time stamp and size did not change since the last scan keep their entry. Thread-safe.
    /// </remarks>
    public sealed class FilterLibrary
    {
        private readonly object _lock = new();
        private IReadOnlyList<string> _roots;
        private Dictionary<string, FilterEntry> _entries = new(StringComparer.OrdinalIgnoreCase);
        private bool _scanned;


        public FilterLibrary(IEnumerable<string> roots)
        {
            _roots = roots.ToList();
        }


        public IReadOnlyList<string> Roots
        {
            get { lock (_lock) return _roots; }
        }

        /// <summary>All effects, sorted by ID. Scans on first use.</summary>
        public IReadOnlyList<FilterEntry> Entries
        {
            get
            {
                lock (_lock)
                {
                    if (!_scanned) ScanCore();
                    return _entries.Values.OrderBy(e => e.Id, StringComparer.OrdinalIgnoreCase).ToList();
                }
            }
        }

        public void SetRoots(IEnumerable<string> roots)
        {
            lock (_lock)
            {
                _roots = roots.ToList();
                _scanned = false;
            }
        }

        /// <summary>Scans the folders again.</summary>
        public void Refresh()
        {
            lock (_lock)
            {
                ScanCore();
            }
        }

        /// <summary>Finds an effect by ID (case-insensitive). Scans on first use.</summary>
        public FilterEntry? Find(string id)
        {
            lock (_lock)
            {
                if (!_scanned) ScanCore();
                return _entries.TryGetValue(id, out var entry) ? entry : null;
            }
        }

        public static string GetId(string root, string path)
        {
            var relative = System.IO.Path.GetRelativePath(root, path);
            return System.IO.Path.ChangeExtension(relative, null).Replace('\\', '/');
        }


        private void ScanCore()
        {
            var previous = _entries;
            var entries = new Dictionary<string, FilterEntry>(StringComparer.OrdinalIgnoreCase);
            foreach (var root in _roots)
            {
                if (string.IsNullOrEmpty(root) || !Directory.Exists(root)) continue;

                IEnumerable<string> files;
                try
                {
                    files = Directory.EnumerateFiles(root, "*.hlsl", SearchOption.AllDirectories).ToList();
                }
                catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException)
                {
                    continue;
                }

                foreach (var file in files)
                {
                    var id = GetId(root, file);
                    var info = new FileInfo(file);
                    if (previous.TryGetValue(id, out var old) && string.Equals(old.Path, info.FullName, StringComparison.OrdinalIgnoreCase)
                        && old.LastWriteTime == info.LastWriteTimeUtc && old.Length == info.Length)
                    {
                        entries[id] = old;
                        continue;
                    }

                    // Only the header: the rest is parsed when the effect is used.
                    FilterEntry entry;
                    try
                    {
                        var header = FilterParser.ReadHeader(info.FullName);
                        entry = new FilterEntry(id, info.FullName, root, info.LastWriteTimeUtc, info.Length, header);
                    }
                    catch (FilterException ex)
                    {
                        entry = new FilterEntry(id, info.FullName, root, info.LastWriteTimeUtc, info.Length, null, ex.Message);
                    }
                    catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException)
                    {
                        entry = new FilterEntry(id, info.FullName, root, info.LastWriteTimeUtc, info.Length, null, ex.Message);
                    }
                    entries[id] = entry;
                }
            }
            _entries = entries;
            _scanned = true;
        }
    }
}

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace NeeView.SuperResolution
{
    /// <summary>
    /// An effect file found by <see cref="SrEffectLibrary"/>.
    /// </summary>
    public sealed class SrEffectEntry
    {
        public SrEffectEntry(string id, string path, string root, DateTime lastWriteTime, long length, SrEffect? effect, string? error)
        {
            Id = id;
            Path = path;
            Root = root;
            LastWriteTime = lastWriteTime;
            Length = length;
            Effect = effect;
            Error = error;
        }

        /// <summary>Path relative to its folder, without extension, with '/' separators (e.g. "Anime4K/Anime4K_Upscale_CNN_x2_M").</summary>
        public string Id { get; }

        public string Path { get; }

        /// <summary>The folder the effect was found in.</summary>
        public string Root { get; }

        public DateTime LastWriteTime { get; }
        public long Length { get; }

        /// <summary>The parsed effect, or null when the file has an error.</summary>
        public SrEffect? Effect { get; }

        /// <summary>Parse error, or null.</summary>
        public string? Error { get; }

        public string DisplayName => Effect?.Description ?? System.IO.Path.GetFileNameWithoutExtension(Path);
    }

    /// <summary>
    /// Finds effect files (*.hlsl) in a list of folders (DESIGN.md §4.1).
    /// </summary>
    /// <remarks>
    /// Folders are given in priority order: an effect in a later folder overrides one with the same
    /// ID in an earlier folder (bundled folder first, user folder last). Files whose time stamp and
    /// size did not change since the last scan are not parsed again. Thread-safe.
    /// </remarks>
    public sealed class SrEffectLibrary
    {
        private readonly object _lock = new();
        private IReadOnlyList<string> _roots;
        private Dictionary<string, SrEffectEntry> _entries = new(StringComparer.OrdinalIgnoreCase);
        private bool _scanned;


        public SrEffectLibrary(IEnumerable<string> roots)
        {
            _roots = roots.ToList();
        }


        public IReadOnlyList<string> Roots
        {
            get { lock (_lock) return _roots; }
        }

        /// <summary>All effects, sorted by ID. Scans on first use.</summary>
        public IReadOnlyList<SrEffectEntry> Entries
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
        public SrEffectEntry? Find(string id)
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
            var entries = new Dictionary<string, SrEffectEntry>(StringComparer.OrdinalIgnoreCase);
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

                    SrEffect? effect = null;
                    string? error = null;
                    try
                    {
                        effect = SrEffectParser.ParseFile(info.FullName);
                    }
                    catch (SrException ex)
                    {
                        error = ex.Message;
                    }
                    catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException)
                    {
                        error = ex.Message;
                    }
                    entries[id] = new SrEffectEntry(id, info.FullName, root, info.LastWriteTimeUtc, info.Length, effect, error);
                }
            }
            _entries = entries;
            _scanned = true;
        }
    }
}

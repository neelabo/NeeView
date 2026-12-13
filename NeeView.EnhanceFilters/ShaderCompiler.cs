using System;
using System.Collections.Concurrent;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Vortice.D3DCompiler;
using Vortice.Direct3D;

namespace NeeView.EnhanceFilters
{
    /// <summary>
    /// Compiles pass sources with d3dcompiler_47 and caches the bytecode in memory and on disk.
    /// </summary>
    /// <remarks>
    /// The cache key is a SHA-256 of the complete pass source (prelude, declarations and expanded
    /// includes), the shader profile, the compile flags and the d3dcompiler version, so any change
    /// to an effect or to NeeView's prelude produces a new key. Thread-safe.
    /// </remarks>
    public sealed class ShaderCompiler
    {
        private const string KeyVersion = "NeeView.EnhanceFilters/1";
        private const ShaderFlags Flags = ShaderFlags.OptimizationLevel3;

        private static readonly Lazy<string> s_compilerVersion = new(() =>
        {
            var path = Path.Combine(Environment.SystemDirectory, "d3dcompiler_47.dll");
            return File.Exists(path) ? FileVersionInfo.GetVersionInfo(path).FileVersion ?? "unknown" : "unknown";
        });

        private readonly ConcurrentDictionary<string, Lazy<byte[]>> _memory = new();
        private readonly ConditionalWeakTable<FilterEffect, byte[][]> _effects = new();
        private int _compiledCount;
        private int _diskHitCount;


        /// <param name="cacheDirectory">Folder for compiled bytecode, or null for a memory-only cache.</param>
        public ShaderCompiler(string? cacheDirectory)
        {
            CacheDirectory = cacheDirectory;
        }


        public string? CacheDirectory { get; }

        public static string CompilerVersion => s_compilerVersion.Value;

        /// <summary>Number of passes compiled since this instance was created.</summary>
        public int CompiledCount => _compiledCount;

        /// <summary>Number of passes loaded from the disk cache since this instance was created.</summary>
        public int DiskHitCount => _diskHitCount;


        /// <summary>
        /// Returns the bytecode for a pass source, compiling it only when no cache entry exists.
        /// The same array instance is returned for the same source.
        /// </summary>
        /// <exception cref="FilterException">Compilation failed; the message holds the compiler output.</exception>
        public byte[] GetBytecode(string source, string sourceName)
        {
            var key = ComputeKey(source);
            var lazy = _memory.GetOrAdd(key, k => new Lazy<byte[]>(() => LoadOrCompile(k, source, sourceName), LazyThreadSafetyMode.ExecutionAndPublication));
            try
            {
                return lazy.Value;
            }
            catch
            {
                _memory.TryRemove(key, out _);
                throw;
            }
        }

        /// <summary>
        /// Returns the bytecode of every pass of an effect (index = pass number - 1), compiling the
        /// passes in parallel when they are not cached. Thread-safe.
        /// </summary>
        /// <exception cref="FilterException">A pass failed to compile.</exception>
        public byte[][] CompileEffect(FilterEffect effect)
        {
            return _effects.GetValue(effect, e =>
            {
                var result = new byte[e.Passes.Count][];
                try
                {
                    Parallel.For(0, e.Passes.Count, i =>
                    {
                        var pass = e.Passes[i];
                        result[i] = GetBytecode(FilterPassSource.Build(e, pass), $"{e.Path} (pass {pass.Number})");
                    });
                }
                catch (AggregateException ex)
                {
                    throw new FilterException(string.Join("\n", ex.InnerExceptions.Select(x => x.Message).Distinct()));
                }
                return result;
            });
        }

        /// <summary>Total size in bytes of the disk cache.</summary>
        public long GetCacheSize()
        {
            if (CacheDirectory is null || !Directory.Exists(CacheDirectory)) return 0;
            return new DirectoryInfo(CacheDirectory).EnumerateFiles("*.cso").Sum(e => e.Length);
        }

        /// <summary>Deletes every cached shader (disk and memory).</summary>
        public void ClearCache()
        {
            _memory.Clear();
            _effects.Clear();
            if (CacheDirectory is null || !Directory.Exists(CacheDirectory)) return;
            foreach (var file in Directory.EnumerateFiles(CacheDirectory).Where(e => e.EndsWith(".cso", StringComparison.OrdinalIgnoreCase) || e.EndsWith(".tmp", StringComparison.OrdinalIgnoreCase)))
            {
                try
                {
                    File.Delete(file);
                }
                catch (IOException)
                {
                    // In use by another process; it will be replaced on the next write.
                }
                catch (UnauthorizedAccessException)
                {
                }
            }
        }

        /// <summary>Compiles without any cache.</summary>
        public static byte[] Compile(string source, string sourceName)
        {
            // Passed as UTF-8 bytes: the string overload gives the compiler the length in characters,
            // which cuts off the end of a source with non-ASCII characters (e.g. comments in Chinese).
            var bytes = Encoding.UTF8.GetBytes(source);
            var result = Compiler.Compile(bytes.AsSpan(), Array.Empty<ShaderMacro>(), null!, FilterPassSource.EntryPoint, sourceName, FilterPassSource.Profile, Flags, out Blob blob, out Blob errorBlob);
            try
            {
                if (result.Failure || blob is null)
                {
                    var message = errorBlob?.AsString()?.Trim();
                    throw new FilterException(string.IsNullOrEmpty(message) ? $"{sourceName}: compilation failed ({result})" : message);
                }
                return blob.AsBytes();
            }
            finally
            {
                blob?.Dispose();
                errorBlob?.Dispose();
            }
        }


        private byte[] LoadOrCompile(string key, string source, string sourceName)
        {
            var file = CacheDirectory is null ? null : Path.Combine(CacheDirectory, key + ".cso");
            if (file is not null && File.Exists(file))
            {
                try
                {
                    var cached = File.ReadAllBytes(file);
                    Interlocked.Increment(ref _diskHitCount);
                    return cached;
                }
                catch (IOException)
                {
                    // Unreadable entry: compile again and overwrite it.
                }
            }

            var bytecode = Compile(source, sourceName);
            Interlocked.Increment(ref _compiledCount);

            if (file is not null)
            {
                try
                {
                    Directory.CreateDirectory(CacheDirectory!);
                    var temp = $"{file}.{Guid.NewGuid():N}.tmp";
                    File.WriteAllBytes(temp, bytecode);
                    File.Move(temp, file, true);
                }
                catch (IOException)
                {
                    // The cache is an optimization; failing to write it is not an error.
                }
                catch (UnauthorizedAccessException)
                {
                }
            }
            return bytecode;
        }

        private static string ComputeKey(string source)
        {
            var header = $"{KeyVersion}\n{CompilerVersion}\n{FilterPassSource.Profile}\n{Flags}\n";
            return Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(header + source)));
        }
    }
}

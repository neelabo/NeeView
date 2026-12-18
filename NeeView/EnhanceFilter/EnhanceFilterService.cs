using NeeLaboratory.ComponentModel;
using NeeLaboratory.Generators;
using NeeView.Properties;
using NeeView.EnhanceFilters;
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace NeeView
{
    /// <summary>
    /// Marks image generation that runs for prefetch, so that the page on screen gets the GPU first.
    /// </summary>
    public static class EnhanceFilterPriority
    {
        private static readonly AsyncLocal<bool> _prefetch = new();

        public static bool IsPrefetch => _prefetch.Value;

        public static IDisposable Prefetch()
        {
            var old = _prefetch.Value;
            _prefetch.Value = true;
            return new AnonymousDisposable(() => _prefetch.Value = old);
        }
    }


    /// <summary>
    /// Enhance filters: filter library, background compilation and GPU worker.
    /// </summary>
    public sealed partial class EnhanceFilterService : IDisposable
    {
        private static readonly Lazy<EnhanceFilterService> _current = new(() =>
        {
            var service = new EnhanceFilterService(
                () => Config.Current.EnhanceFilterSetting.FilterFolder,
                SaveDataProfile.ShaderCachePath,
                () => Config.Current.EnhanceFilterSetting.MaxInputPixels);
            // Application lifetime: the subscriptions are never removed.
            Config.Current.EnhanceFilterSetting.SubscribePropertyChanged(nameof(EnhanceFilterSettingConfig.FilterFolder), (s, e) => service.Refresh());
            // Compile the filters as soon as they are chosen (also when the effect profile changes), and
            // again after the filter files were read again.
            var config = Config.Current.ImageEnhanceFilter;
            config.PropertyChanged += (s, e) => service.RequestCompile(config.Snapshot);
            service.EffectsChanged += (s, e) => service.RequestCompile(config.Snapshot);
            service.RequestCompile(config.Snapshot);
            return service;
        });

        private readonly Func<string> _folder;
        private readonly Func<int> _maxInputPixels;
        private readonly ShaderCompiler _compiler;
        private readonly FilterLibrary _library;
        private readonly Lazy<FilterWorker> _worker;
        private readonly ConditionalWeakTable<FilterEffect, string> _compileErrors = new();
        private readonly ConditionalWeakTable<object, IReadOnlyList<FilterEffect>> _appliedEffects = new();
        private readonly ConditionalWeakTable<object, string> _runErrors = new();
        private readonly HashSet<string> _reportedRunErrors = new();
        private int _version;
        private bool _disposed;


        /// <param name="folder">Filter folder; its subfolders are searched too.</param>
        /// <param name="cacheDirectory">Compiled shader cache folder, or null for a memory-only cache.</param>
        /// <param name="maxInputPixels">Images with more source pixels are not processed.</param>
        public EnhanceFilterService(Func<string> folder, string? cacheDirectory, Func<int> maxInputPixels)
        {
            _folder = folder;
            _maxInputPixels = maxInputPixels;
            _compiler = new ShaderCompiler(cacheDirectory);
            _library = new FilterLibrary(folder());
            _worker = new Lazy<FilterWorker>(() => new FilterWorker(_compiler), LazyThreadSafetyMode.ExecutionAndPublication);
        }


        private static EnhanceFilterService? _override;

        [ThreadStatic]
        private static bool _skipUnreadFilters;

        public static EnhanceFilterService Current => _override ?? _current.Value;

        /// <summary>
        /// Replaces <see cref="Current"/> (unit tests only). Pass null to restore the default.
        /// </summary>
        internal static void OverrideCurrent(EnhanceFilterService? service)
        {
            _override = service;
        }

        /// <summary>
        /// Within this scope, on this thread, filters whose files have not been read yet are left out instead of
        /// read (see <see cref="WillRun"/>). For the UI thread: reading a large filter takes about half a second,
        /// and the compile threads read it anyway.
        /// </summary>
        public static IDisposable SkipUnreadFilters()
        {
            var old = _skipUnreadFilters;
            _skipUnreadFilters = true;
            return new AnonymousDisposable(() => _skipUnreadFilters = old);
        }

        /// <summary>
        /// Raised when the effect files may have changed (folder changed or refreshed).
        /// </summary>
        [Subscribable]
        public event EventHandler? EffectsChanged;

        /// <summary>
        /// Raised when a filter failed to compile (on a compile thread).
        /// </summary>
        [Subscribable]
        public event EventHandler? CompileErrorsChanged;

        /// <summary>
        /// Raised when the filters failed to run on a page, once for each reason until <see cref="Refresh"/> (on any thread).
        /// </summary>
        [Subscribable]
        public event EventHandler<EnhanceFilterRunFailedEventArgs>? RunFailed;

        public FilterLibrary Library => _library;

        internal ShaderCompiler Compiler => _compiler;

        /// <summary>
        /// Incremented whenever the effect files may have changed or a compilation ended; part of the picture cache key.
        /// </summary>
        public int Version => _version;


        /// <summary>
        /// Scans the filter folder again (e.g. after the user added or edited a filter).
        /// </summary>
        public void Refresh()
        {
            _library.SetFolder(_folder());
            _library.Refresh();
            // Compile again: an unchanged filter keeps its instance, but a file it includes may have been fixed.
            _compileErrors.Clear();
            lock (_reportedRunErrors)
            {
                _reportedRunErrors.Clear();
            }
            Interlocked.Increment(ref _version);
            EffectsChanged?.Invoke(this, EventArgs.Empty);
        }

        /// <summary>
        /// Why the filter cannot be used: its file error, or the compile error once it has been run; otherwise null.
        /// </summary>
        /// <remarks>Does not parse the filter: a filter that has not been used yet only reports header errors.</remarks>
        public string? GetError(FilterEntry entry)
        {
            if (entry.Error is not null) return entry.Error;
            if (!entry.IsLoaded || entry.Effect is null) return null;
            return _compileErrors.TryGetValue(entry.Effect, out var error) ? error : null;
        }

        /// <summary>
        /// Opens the filter folder in the file manager, creating it when missing.
        /// </summary>
        public void OpenFilterFolder()
        {
            if (_disposed) return;

            var path = _folder();

            try
            {
                var directory = new DirectoryInfo(path);
                if (!directory.Exists)
                {
                    directory.Create();
                }
                ExternalProcess.OpenWithFileManager(path, true, new ExternalProcessOptions() { IsThrowException = true });
            }
            catch (Exception ex)
            {
                new MessageDialog(TextResources.GetString("Effect.EnhanceFilter.OpenFolderError"), ex.Message).ShowDialog();
            }
        }

        public long GetCacheSize() => _compiler.GetCacheSize();

        /// <summary>
        /// Deletes the compiled shaders, then compiles the filters of the settings again in the background.
        /// </summary>
        public void ClearCache()
        {
            CancelCompiles();
            _compiler.ClearCache();

            List<string> ids;
            lock (_requestLock)
            {
                ids = _requestedIds;
            }
            var sequence = Interlocked.Increment(ref _requestSequence);
            Task.Run(() => RequestCompileCore(ids, sequence));
        }

        /// <summary>
        /// Target pixel size for a requested picture size. A zero width or height keeps the aspect ratio.
        /// </summary>
        public static (int Width, int Height) GetTargetSize(Size size, int sourceWidth, int sourceHeight)
        {
            double width = size.Width, height = size.Height;
            if (width <= 0 && height <= 0) return (sourceWidth, sourceHeight);
            if (width <= 0) width = height * sourceWidth / sourceHeight;
            if (height <= 0) height = width * sourceHeight / sourceWidth;
            return (Math.Max(1, (int)Math.Round(width)), Math.Max(1, (int)Math.Round(height)));
        }

        /// <summary>
        /// True when at least one enabled layer would run for a picture of this size.
        /// </summary>
        /// <remarks>
        /// Whether a filter runs is decided by the filter itself (its //!WHEN): there is no rule of
        /// NeeView's own such as "only when upscaling".
        /// </remarks>
        /// <param name="size">The requested picture size (a zero width or height keeps the aspect ratio; empty = the source size)</param>
        /// <param name="sourceSize">The image size, with the EXIF orientation applied</param>
        public bool WillRun(EnhanceFilterSnapshot config, Size size, Size sourceSize)
        {
            if (_disposed || !config.IsActive) return false;
            return SelectLayers(ResolveLayers(config), size, (int)Math.Round(sourceSize.Width), (int)Math.Round(sourceSize.Height)).Count > 0;
        }

        /// <summary>
        /// Decodes the image (at its own size, or at the limited size) and runs the enabled filter layers whose
        /// conditions hold. Returns the result as BGRA pixels (its size may differ from the target), so that a
        /// caller that resizes it further does not need a bitmap of the full result first. The caller records
        /// the filters of the picture it makes from it with <see cref="SetAppliedEffects"/>.
        /// </summary>
        /// <param name="size">The requested picture size (a zero width or height keeps the aspect ratio; empty = the source size)</param>
        /// <param name="limitedSize">The size the image is limited to by the maximum image size, or empty when it is not limited</param>
        /// <returns>The result, or null when the filters do not apply (no layer runs at this size,
        /// image too large, no usable layer, or filters not ready).</returns>
        public EnhanceFilterResult? TryRun(Stream stream, BitmapInfo? info, Size size, Size limitedSize, EnhanceFilterSnapshot config, CancellationToken token)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            if (!config.IsActive) return null;

            // Nothing to do at this size, or the filters are not ready: skip decoding (the size of the image is known before decoding).
            if (!limitedSize.IsEmpty)
            {
                if (SelectReadyLayers(config, size, (int)Math.Round(limitedSize.Width), (int)Math.Round(limitedSize.Height), token) is null) return null;
            }
            else if (info is not null && info.PixelWidth > 0 && info.PixelHeight > 0)
            {
                var (width, height) = info.IsTranspose ? (info.PixelHeight, info.PixelWidth) : (info.PixelWidth, info.PixelHeight);
                if (SelectReadyLayers(config, size, width, height, token) is null) return null;
            }

            // The default decoder applies the EXIF orientation.
            var source = DefaultBitmapFactory.Create(stream, info, limitedSize, token);
            var (targetWidth, targetHeight) = GetTargetSize(size, source.PixelWidth, source.PixelHeight);

            token.ThrowIfCancellationRequested();
            var selected = SelectReadyLayers(config, size, source.PixelWidth, source.PixelHeight, token);
            if (selected is null) return null;

            var image = _worker.Value.Run(ToImage(source), targetWidth, targetHeight, selected, !EnhanceFilterPriority.IsPrefetch, token);
            return image is null ? null : new EnhanceFilterResult(image, selected.Select(e => e.Effect).ToList());
        }

        /// <summary>
        /// Records the filters a picture was made with.
        /// </summary>
        public void SetAppliedEffects(object picture, IReadOnlyList<FilterEffect> effects)
        {
            _appliedEffects.AddOrUpdate(picture, effects);
        }

        /// <summary>
        /// The filters a picture was made with (see <see cref="SetAppliedEffects"/>): empty for a picture made without them.
        /// </summary>
        public IReadOnlyList<FilterEffect> GetAppliedEffects(object? picture)
        {
            return picture is not null && _appliedEffects.TryGetValue(picture, out var effects) ? effects : [];
        }

        /// <summary>
        /// Records that a picture was made without the filters because they failed to run on it (see <see cref="RunFailed"/>).
        /// </summary>
        public void SetRunError(object picture, string error)
        {
            _runErrors.AddOrUpdate(picture, error);

            bool isNew;
            lock (_reportedRunErrors)
            {
                isNew = _reportedRunErrors.Add(error);
            }
            if (isNew)
            {
                RunFailed?.Invoke(this, new EnhanceFilterRunFailedEventArgs(error));
            }
        }

        /// <summary>
        /// Why the filters failed to run on a picture (see <see cref="SetRunError"/>), or null.
        /// </summary>
        public string? GetRunError(object? picture)
        {
            return picture is not null && _runErrors.TryGetValue(picture, out var error) ? error : null;
        }

        /// <summary>
        /// The layers that run at this size, when they are all ready (see IsReady); null when no layer runs or
        /// they are not ready. A filter that failed to compile meanwhile is left out and the layers are selected again.
        /// </summary>
        private List<FilterLayer>? SelectReadyLayers(EnhanceFilterSnapshot config, Size size, int sourceWidth, int sourceHeight, CancellationToken token)
        {
            while (true)
            {
                var selected = SelectLayers(ResolveLayers(config), size, sourceWidth, sourceHeight);
                if (selected.Count == 0) return null;
                if (IsReady(selected, token)) return selected;
                if (!selected.Any(e => _compileErrors.TryGetValue(e.Effect, out _))) return null;
            }
        }

        /// <summary>
        /// The layers that run for this picture size, or none when the image is too large.
        /// </summary>
        private List<FilterLayer> SelectLayers(List<FilterLayer> layers, Size size, int sourceWidth, int sourceHeight)
        {
            if (layers.Count == 0 || sourceWidth <= 0 || sourceHeight <= 0) return [];
            if (IsTooLarge(sourceWidth, sourceHeight)) return [];
            var (targetWidth, targetHeight) = GetTargetSize(size, sourceWidth, sourceHeight);
            return FilterRunner.SelectLayers(sourceWidth, sourceHeight, targetWidth, targetHeight, layers);
        }

        /// <summary>
        /// True when the image has more pixels than the filters take: then no layer runs.
        /// </summary>
        private bool IsTooLarge(int sourceWidth, int sourceHeight)
        {
            return (long)sourceWidth * sourceHeight > _maxInputPixels();
        }

        private List<FilterLayer> ResolveLayers(EnhanceFilterSnapshot config)
        {
            var layers = new List<FilterLayer>();
            foreach (var layer in config.Layers)
            {
                // A missing or broken filter is skipped (the effect panel shows why).
                var effect = FindUsableEffect(layer.EffectId);
                if (effect is null) continue;
                layers.Add(new FilterLayer(effect, layer.Parameters));
            }
            return layers;
        }

        /// <summary>
        /// The filter, or null when it does not exist, is broken or failed to compile. Reads the filter file when
        /// needed, unless within <see cref="SkipUnreadFilters"/>.
        /// </summary>
        private FilterEffect? FindUsableEffect(string id)
        {
            var entry = _library.Find(id);
            if (entry is null || (_skipUnreadFilters && !entry.IsLoaded)) return null;
            var effect = entry.Effect;
            return effect is null || _compileErrors.TryGetValue(effect, out _) ? null : effect;
        }

        private static FilterImage ToImage(BitmapSource source)
        {
            var bgra = source.Format == PixelFormats.Bgra32 ? source : new FormatConvertedBitmap(source, PixelFormats.Bgra32, null, 0);
            var pixels = new byte[bgra.PixelWidth * bgra.PixelHeight * 4];
            bgra.CopyPixels(pixels, bgra.PixelWidth * 4, 0);
            return new FilterImage(bgra.PixelWidth, bgra.PixelHeight, pixels);
        }

        public static BitmapSource ToBitmapSource(FilterImage image)
        {
            var bitmap = BitmapSource.Create(image.Width, image.Height, 96.0, 96.0, PixelFormats.Bgra32, null, image.Pixels, image.Stride);
            bitmap.Freeze();
            return bitmap;
        }


        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;
            CancelCompiles();
            if (_worker.IsValueCreated) _worker.Value.Dispose();
        }
    }
}

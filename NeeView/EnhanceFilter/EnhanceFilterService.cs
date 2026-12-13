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
    /// Enhance filters: filter library, compile cache and GPU worker.
    /// </summary>
    public sealed partial class EnhanceFilterService : IDisposable
    {
        private static readonly Lazy<EnhanceFilterService> _current = new(() =>
        {
            var service = new EnhanceFilterService(
                () => [SaveDataProfile.BundledEnhanceFiltersFolder, Config.Current.EnhanceFilterSetting.FilterFolder],
                SaveDataProfile.ShaderCachePath,
                () => Config.Current.EnhanceFilterSetting.MaxInputPixels);
            // Application lifetime: the subscription is never removed.
            Config.Current.EnhanceFilterSetting.SubscribePropertyChanged(nameof(EnhanceFilterSettingConfig.FilterFolder), (s, e) => service.Refresh());
            return service;
        });

        private readonly Func<IEnumerable<string>> _roots;
        private readonly Func<int> _maxInputPixels;
        private readonly ShaderCompiler _compiler;
        private readonly FilterLibrary _library;
        private readonly Lazy<FilterWorker> _worker;
        private readonly ConditionalWeakTable<FilterEffect, string> _compileErrors = new();
        private int _version;
        private bool _disposed;


        /// <param name="roots">Effect folders in priority order (bundled first, user last).</param>
        /// <param name="cacheDirectory">Compiled shader cache folder, or null for a memory-only cache.</param>
        /// <param name="maxInputPixels">Images with more source pixels are not processed.</param>
        public EnhanceFilterService(Func<IEnumerable<string>> roots, string? cacheDirectory, Func<int> maxInputPixels)
        {
            _roots = roots;
            _maxInputPixels = maxInputPixels;
            _compiler = new ShaderCompiler(cacheDirectory);
            _library = new FilterLibrary(roots());
            _worker = new Lazy<FilterWorker>(() => new FilterWorker(_compiler), LazyThreadSafetyMode.ExecutionAndPublication);
        }


        private static EnhanceFilterService? _override;

        public static EnhanceFilterService Current => _override ?? _current.Value;

        /// <summary>
        /// Replaces <see cref="Current"/> (unit tests only). Pass null to restore the default.
        /// </summary>
        internal static void OverrideCurrent(EnhanceFilterService? service)
        {
            _override = service;
        }

        /// <summary>
        /// Raised when the effect files may have changed (folder changed or refreshed).
        /// </summary>
        [Subscribable]
        public event EventHandler? EffectsChanged;

        /// <summary>
        /// Raised when a filter failed to compile (on the thread that compiled it).
        /// </summary>
        [Subscribable]
        public event EventHandler? CompileErrorsChanged;

        public FilterLibrary Library => _library;

        public ShaderCompiler Compiler => _compiler;

        /// <summary>
        /// Incremented whenever the effect files may have changed; part of the picture cache key.
        /// </summary>
        public int Version => _version;

        public string? AdapterName => _worker.IsValueCreated ? _worker.Value.AdapterName : null;


        /// <summary>
        /// Scans the effect folders again (e.g. after the user added or edited a filter).
        /// </summary>
        public void Refresh()
        {
            _library.SetRoots(_roots());
            _library.Refresh();
            // Compile again: an unchanged filter keeps its instance, but a file it includes may have been fixed.
            _compileErrors.Clear();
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
        /// Opens the user filter folder in the file manager, creating it when missing.
        /// </summary>
        public void OpenFilterFolder()
        {
            if (_disposed) return;

            var path = Config.Current.EnhanceFilterSetting.FilterFolder;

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

        public void ClearCache()
        {
            _compiler.ClearCache();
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
        public bool WillRun(ImageEnhanceFilterConfig config, Size size, Size sourceSize)
        {
            if (_disposed || !config.IsActive) return false;
            return SelectLayers(ResolveLayers(config), size, (int)Math.Round(sourceSize.Width), (int)Math.Round(sourceSize.Height)).Count > 0;
        }

        /// <summary>
        /// Decodes the image at its own size and runs the enabled filter layers whose conditions hold.
        /// </summary>
        /// <param name="size">The requested picture size (a zero width or height keeps the aspect ratio; empty = the source size)</param>
        /// <returns>The filtered bitmap (its size may differ from the target), or null when the
        /// filters do not apply (no layer runs at this size, image too large, no usable layer).</returns>
        public BitmapSource? TryCreate(Stream stream, BitmapInfo? info, Size size, ImageEnhanceFilterConfig config, CancellationToken token)
        {
            var output = TryRun(stream, info, size, config, token);
            return output is null ? null : ToBitmapSource(output);
        }

        /// <summary>
        /// Same as <see cref="TryCreate"/>, but returns the result as BGRA pixels, so that a caller that
        /// resizes it further does not need a bitmap of the full result first.
        /// </summary>
        public FilterImage? TryRun(Stream stream, BitmapInfo? info, Size size, ImageEnhanceFilterConfig config, CancellationToken token)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            if (!config.IsActive) return null;

            var layers = ResolveLayers(config);
            if (layers.Count == 0) return null;

            // Nothing to do at this size: skip decoding (the size of the image is known before decoding).
            if (info is not null && info.PixelWidth > 0 && info.PixelHeight > 0)
            {
                var (width, height) = info.IsTranspose ? (info.PixelHeight, info.PixelWidth) : (info.PixelWidth, info.PixelHeight);
                if (SelectLayers(layers, size, width, height).Count == 0) return null;
            }

            // Decoded at its own size; the default decoder applies the EXIF orientation.
            var source = DefaultBitmapFactory.Create(stream, info, Size.Empty, token);
            var (targetWidth, targetHeight) = GetTargetSize(size, source.PixelWidth, source.PixelHeight);

            // Compile here (may take seconds the first time) so that the GPU queue is not held up.
            // Only the layers that will run are compiled; a layer that fails is dropped and the
            // conditions are evaluated again, since the sizes after it change.
            List<FilterLayer> selected;
            while (true)
            {
                token.ThrowIfCancellationRequested();
                selected = SelectLayers(layers, size, source.PixelWidth, source.PixelHeight);
                if (selected.Count == 0) return null;

                var failed = selected.FirstOrDefault(e => !TryCompile(e.Effect));
                if (failed is null) break;
                layers.Remove(failed);
            }

            return _worker.Value.Run(ToImage(source), targetWidth, targetHeight, selected, !EnhanceFilterPriority.IsPrefetch, token);
        }

        /// <summary>
        /// The layers that run for this picture size, or none when the image is too large.
        /// </summary>
        private List<FilterLayer> SelectLayers(List<FilterLayer> layers, Size size, int sourceWidth, int sourceHeight)
        {
            if (layers.Count == 0 || sourceWidth <= 0 || sourceHeight <= 0) return [];
            if ((long)sourceWidth * sourceHeight > _maxInputPixels()) return [];
            var (targetWidth, targetHeight) = GetTargetSize(size, sourceWidth, sourceHeight);
            return FilterRunner.SelectLayers(sourceWidth, sourceHeight, targetWidth, targetHeight, layers);
        }

        /// <summary>
        /// Compiles the filter, or returns false when it does not compile. A failure is remembered
        /// until <see cref="Refresh"/>, so that a broken filter is not compiled again for every page.
        /// </summary>
        private bool TryCompile(FilterEffect effect)
        {
            if (_compileErrors.TryGetValue(effect, out _)) return false;

            try
            {
                _compiler.CompileEffect(effect);
                return true;
            }
            catch (FilterException ex)
            {
                Debug.WriteLine($"ImageEnhanceFilter: {ex.Message}");
                _compileErrors.AddOrUpdate(effect, ex.Message);
                CompileErrorsChanged?.Invoke(this, EventArgs.Empty);
                return false;
            }
        }

        private List<FilterLayer> ResolveLayers(ImageEnhanceFilterConfig config)
        {
            var layers = new List<FilterLayer>();
            foreach (var layer in config.Layers)
            {
                if (!layer.IsEnabled || string.IsNullOrEmpty(layer.EffectId)) continue;
                // A missing or broken filter is skipped (the effect panel shows why).
                var entry = _library.Find(layer.EffectId);
                if (entry?.Effect is null || _compileErrors.TryGetValue(entry.Effect, out _)) continue;
                layers.Add(new FilterLayer(entry.Effect, layer.GetParameterDictionary()));
            }
            return layers;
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
            if (_worker.IsValueCreated) _worker.Value.Dispose();
        }
    }
}

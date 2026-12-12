using NeeLaboratory.ComponentModel;
using NeeLaboratory.Generators;
using NeeView.Properties;
using NeeView.SuperResolution;
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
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
    public static class SuperResolutionPriority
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
    /// Super-resolution filters: effect library, compile cache and GPU worker (DESIGN.md §4).
    /// </summary>
    public sealed partial class SuperResolutionService : IDisposable
    {
        private static readonly Lazy<SuperResolutionService> _current = new(() =>
        {
            var service = new SuperResolutionService(
                () => [SaveDataProfile.BundledShadersFolder, Config.Current.Shader.ShaderFolder],
                SaveDataProfile.ShaderCachePath,
                () => Config.Current.Shader.MaxInputPixels);
            // Application lifetime: the subscription is never removed.
            Config.Current.Shader.SubscribePropertyChanged(nameof(ShaderConfig.ShaderFolder), (s, e) => service.Refresh());
            return service;
        });

        private readonly Func<IEnumerable<string>> _roots;
        private readonly Func<int> _maxInputPixels;
        private readonly SrShaderCompiler _compiler;
        private readonly SrEffectLibrary _library;
        private readonly Lazy<SrWorker> _worker;
        private readonly ConditionalWeakTable<SrEffect, string> _compileErrors = new();
        private int _version;
        private bool _disposed;


        /// <param name="roots">Effect folders in priority order (bundled first, user last).</param>
        /// <param name="cacheDirectory">Compiled shader cache folder, or null for a memory-only cache.</param>
        /// <param name="maxInputPixels">Images with more source pixels are not processed.</param>
        public SuperResolutionService(Func<IEnumerable<string>> roots, string? cacheDirectory, Func<int> maxInputPixels)
        {
            _roots = roots;
            _maxInputPixels = maxInputPixels;
            _compiler = new SrShaderCompiler(cacheDirectory);
            _library = new SrEffectLibrary(roots());
            _worker = new Lazy<SrWorker>(() => new SrWorker(_compiler), LazyThreadSafetyMode.ExecutionAndPublication);
        }


        private static SuperResolutionService? _override;

        public static SuperResolutionService Current => _override ?? _current.Value;

        /// <summary>
        /// Replaces <see cref="Current"/> (unit tests only). Pass null to restore the default.
        /// </summary>
        internal static void OverrideCurrent(SuperResolutionService? service)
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

        public SrEffectLibrary Library => _library;

        public SrShaderCompiler Compiler => _compiler;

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
        public string? GetError(SrEffectEntry entry)
        {
            if (entry.Effect is null) return entry.Error;
            return _compileErrors.TryGetValue(entry.Effect, out var error) ? error : null;
        }

        /// <summary>
        /// Opens the user filter folder in the file manager, creating it when missing.
        /// </summary>
        public void OpenShaderFolder()
        {
            if (_disposed) return;

            var path = Config.Current.Shader.ShaderFolder;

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
                new MessageDialog(TextResources.GetString("Effect.SuperResolution.OpenFolderError"), ex.Message).ShowDialog();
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
        /// True when the picture is shown larger than its source in both directions.
        /// </summary>
        public static bool IsUpscale(Size target, Size source)
        {
            return target.Width > source.Width + 0.5 && target.Height > source.Height + 0.5;
        }

        /// <summary>
        /// Decodes the image at its own size and runs the enabled filter layers.
        /// </summary>
        /// <returns>The filtered bitmap (its size may differ from the target), or null when the
        /// filters do not apply (not an upscale, image too large, no usable layer, no layer ran).</returns>
        public BitmapSource? TryCreate(Stream stream, BitmapInfo? info, Size size, SuperResolutionConfig config, CancellationToken token)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            if (!config.IsActive) return null;

            var layers = ResolveLayers(config);
            if (layers.Count == 0) return null;

            // Decoded at its own size; the default decoder applies the EXIF orientation.
            var source = DefaultBitmapFactory.Create(stream, info, Size.Empty, token);
            var (targetWidth, targetHeight) = GetTargetSize(size, source.PixelWidth, source.PixelHeight);
            if (!IsUpscale(new Size(targetWidth, targetHeight), new Size(source.PixelWidth, source.PixelHeight))) return null;
            if ((long)source.PixelWidth * source.PixelHeight > _maxInputPixels()) return null;

            // Compile here (may take seconds the first time) so that the GPU queue is not held up.
            for (int i = layers.Count - 1; i >= 0; i--)
            {
                token.ThrowIfCancellationRequested();
                if (!TryCompile(layers[i].Effect))
                {
                    layers.RemoveAt(i);
                }
            }
            if (layers.Count == 0) return null;

            var output = _worker.Value.Run(ToImage(source), targetWidth, targetHeight, layers, !SuperResolutionPriority.IsPrefetch, token);
            return output is null ? null : ToBitmapSource(output);
        }

        /// <summary>
        /// Compiles the filter, or returns false when it does not compile. A failure is remembered
        /// until <see cref="Refresh"/>, so that a broken filter is not compiled again for every page.
        /// </summary>
        private bool TryCompile(SrEffect effect)
        {
            if (_compileErrors.TryGetValue(effect, out _)) return false;

            try
            {
                _compiler.CompileEffect(effect);
                return true;
            }
            catch (SrException ex)
            {
                Debug.WriteLine($"SuperResolution: {ex.Message}");
                _compileErrors.AddOrUpdate(effect, ex.Message);
                CompileErrorsChanged?.Invoke(this, EventArgs.Empty);
                return false;
            }
        }

        private List<SrLayer> ResolveLayers(SuperResolutionConfig config)
        {
            var layers = new List<SrLayer>();
            foreach (var layer in config.Layers)
            {
                if (!layer.IsEnabled || string.IsNullOrEmpty(layer.EffectId)) continue;
                var entry = _library.Find(layer.EffectId);
                if (entry?.Effect is null)
                {
                    Debug.WriteLine($"SuperResolution: skip '{layer.EffectId}': {entry?.Error ?? "not found"}");
                    continue;
                }
                layers.Add(new SrLayer(entry.Effect, layer.GetParameterDictionary()));
            }
            return layers;
        }

        private static SrImage ToImage(BitmapSource source)
        {
            var bgra = source.Format == PixelFormats.Bgra32 ? source : new FormatConvertedBitmap(source, PixelFormats.Bgra32, null, 0);
            var pixels = new byte[bgra.PixelWidth * bgra.PixelHeight * 4];
            bgra.CopyPixels(pixels, bgra.PixelWidth * 4, 0);
            return new SrImage(bgra.PixelWidth, bgra.PixelHeight, pixels);
        }

        private static BitmapSource ToBitmapSource(SrImage image)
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

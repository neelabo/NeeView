using PhotoSauce.MagicScaler;
using System;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Media.Imaging;

namespace NeeView
{
    public enum ResizeUpscaler
    {
        [AliasName("Word.None")]
        None,
        ACNet,
        Waifu2x,
        Waifu2xNoise1,
    }

    // One device session shared by the visible pages. Preloading and thumbnails never enter here.
    internal static class ResizeUpscaleFilter
    {
        private static readonly SemaphoreSlim _gate = new(1);
        private static WinMlUpscaler? _upscaler;

        internal static string ModelPath(ResizeUpscaler kind) =>
            Path.Combine(AppContext.BaseDirectory, "Libraries", "Upscalers", kind + ".onnx");

        private static readonly ResizeUpscaler[] _installed = Enum.GetValues<ResizeUpscaler>()
            .Where(k => k != ResizeUpscaler.None && OperatingSystem.IsWindowsVersionAtLeast(10, 0, 19041)
                && File.Exists(ModelPath(k))).ToArray();

        internal static bool IsInstalled(ResizeUpscaler kind) => _installed.Contains(kind);

        internal static bool CanUpscale(int width, int height, int targetWidth, int targetHeight)
        {
            // Limit the temporary 2x BGR buffer to 48 MB, even for very long strips.
            return width > 0 && height > 0 && width < targetWidth && height < targetHeight
                && (long)width * height <= 4_000_000 && (long)targetWidth * targetHeight <= 16_777_216;
        }

        public static async Task<BitmapSource?> CreateAsync(IStreamSource source, BitmapInfo info,
            ResizeUpscaler kind, Size target, ProcessImageSettings settings, CancellationToken token)
        {
            if (!OperatingSystem.IsWindowsVersionAtLeast(10, 0, 19041) || !IsInstalled(kind)) return null;

            await _gate.WaitAsync(token).ConfigureAwait(false);
            try
            {
                using var stream = await source.OpenStreamAsync(token).ConfigureAwait(false);
                var bitmap = DefaultBitmapFactory.Create(stream, info, Size.Empty, token);
                if (bitmap.HasAlpha() != false ||
                    !CanUpscale(bitmap.PixelWidth, bitmap.PixelHeight, (int)target.Width, (int)target.Height)) return null;

                token.ThrowIfCancellationRequested();
                if (_upscaler?.Kind != kind)
                {
                    _upscaler?.Dispose();
                    _upscaler = null;
                    _upscaler = new WinMlUpscaler(kind);
                }

                IPixelSource pixels;
                try
                {
                    pixels = _upscaler.Process(bitmap, token);
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    _upscaler.Dispose();
                    _upscaler = null;
                    throw;
                }

                token.ThrowIfCancellationRequested();
                return MagicScalerBitmapDecoder.Create(pixels, target, settings);
            }
            finally
            {
                _gate.Release();
            }
        }

        public static async Task ReleaseAsync()
        {
            if (!OperatingSystem.IsWindowsVersionAtLeast(10, 0, 19041)) return;
            await _gate.WaitAsync().ConfigureAwait(false);
            try
            {
                _upscaler?.Dispose();
                _upscaler = null;
            }
            finally
            {
                _gate.Release();
            }
        }
    }
}

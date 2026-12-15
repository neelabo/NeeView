using PhotoSauce.MagicScaler;
using System;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices.WindowsRuntime;
using System.Runtime.Versioning;
using System.Threading;
using System.Windows.Media.Imaging;
using Windows.AI.MachineLearning;
using WpfFormats = System.Windows.Media.PixelFormats;

namespace NeeView
{
    // Model contract: a single square NHWC BGR byte tile in and out.
    // A model can require additional context on each side of its input.
    [SupportedOSPlatform("windows10.0.19041")]
    internal sealed class WinMlUpscaler : IDisposable
    {
        private readonly LearningModelSession _session;
        private readonly LearningModelBinding _binding;
        private readonly TensorUInt8Bit _output;
        private readonly long[] _shape;
        private readonly int _side;
        private readonly int _tile;
        private readonly byte[] _inputBytes;
        private readonly byte[] _outputBytes;

        public ResizeUpscaler Kind { get; }

        public WinMlUpscaler(ResizeUpscaler kind)
        {
            Kind = kind;
            var path = ResizeUpscaleFilter.ModelPath(kind);
            using var model = LearningModel.LoadFromFilePath(path);
            _shape = ((TensorFeatureDescriptor)model.InputFeatures.Single()).Shape.ToArray();
            var output = ((TensorFeatureDescriptor)model.OutputFeatures.Single()).Shape.ToArray();
            _side = checked((int)_shape[1]);
            _tile = checked((int)output[1] / 2);
            if (_tile < 32 || _side > 1024 || _side < _tile || (_side - _tile) % 2 != 0 ||
                !_shape.SequenceEqual([1L, _side, _side, 3L]) || !output.SequenceEqual([1L, _tile * 2, _tile * 2, 3L]))
            {
                throw new InvalidDataException(path);
            }

            _inputBytes = new byte[_side * _side * 3];
            _outputBytes = new byte[_tile * _tile * 12];
            _session = new LearningModelSession(model, new LearningModelDevice(LearningModelDeviceKind.DirectXHighPerformance));
            _binding = new LearningModelBinding(_session);
            _output = TensorUInt8Bit.CreateFromBuffer(output, _outputBytes.AsBuffer());
            _binding.Bind("dst", _output);
        }

        public IPixelSource Process(BitmapSource image, CancellationToken token)
        {
            int w = image.PixelWidth, h = image.PixelHeight;
            int halo = (_side - _tile) / 2;
            var pixels = new byte[checked(w * h * 3)];
            if (image.Format != WpfFormats.Bgr24)
            {
                image = new FormatConvertedBitmap(image, WpfFormats.Bgr24, null, 0);
            }
            image.CopyPixels(pixels, w * 3, 0);

            var result = new byte[checked(w * h * 12)];
            for (int y = 0; y < h; y += _tile)
            for (int x = 0; x < w; x += _tile)
            {
                token.ThrowIfCancellationRequested();
                CopyTile(pixels, w, h, x - halo, y - halo, _inputBytes, _side);

                // Rebinding is required to upload the new pixels on every evaluation.
                using var input = TensorUInt8Bit.CreateFromBuffer(_shape, _inputBytes.AsBuffer());
                _binding.Bind("src", input);
                _session.Evaluate(_binding, "");
                token.ThrowIfCancellationRequested();

                int length = Math.Min(w - x, _tile) * 6;
                for (int row = 0; row < Math.Min(h - y, _tile) * 2; row++)
                {
                    Array.Copy(_outputBytes, row * _tile * 6, result, ((y * 2 + row) * w + x) * 6, length);
                }
            }

            return new BgrSource(result, w * 2, h * 2);
        }

        // Replicate edge pixels outside the source. Interior tiles read their actual neighbours.
        internal static void CopyTile(byte[] pixels, int width, int height, int x, int y, byte[] tile, int side)
        {
            int left = Math.Max(-x, 0);
            int right = Math.Min(side, width - x);
            for (int i = 0; i < side; i++)
            {
                int src = (Math.Clamp(y + i, 0, height - 1) * width + Math.Max(x, 0)) * 3;
                int dst = i * side * 3;
                Array.Copy(pixels, src, tile, dst + left * 3, (right - left) * 3);
                for (int j = 0; j < left; j++)
                    Array.Copy(pixels, src, tile, dst + j * 3, 3);
                for (int j = right; j < side; j++)
                    Array.Copy(tile, dst + (right - 1) * 3, tile, dst + j * 3, 3);
            }
        }

        public void Dispose()
        {
            _binding.Clear();
            _output.Dispose();
            _session.Dispose();
        }

        private sealed class BgrSource(byte[] pixels, int width, int height) : IPixelSource
        {
            public Guid Format => PixelFormats.Bgr24bpp;
            public int Width => width;
            public int Height => height;

            public void CopyPixels(Rectangle sourceArea, int cbStride, Span<byte> buffer)
            {
                for (int i = 0; i < sourceArea.Height; i++)
                {
                    pixels.AsSpan(((sourceArea.Y + i) * Width + sourceArea.X) * 3, sourceArea.Width * 3)
                        .CopyTo(buffer.Slice(i * cbStride));
                }
            }
        }
    }
}

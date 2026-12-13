using PhotoSauce.MagicScaler;
using System;

namespace NeeView
{
    /// <summary>
    /// Raw BGRA pixels (straight alpha) as a MagicScaler pixel source, so that a bitmap in memory can be
    /// resized without being encoded to an image file first.
    /// </summary>
    public sealed class BgraPixelSource : IPixelSource
    {
        private readonly byte[] _pixels;
        private readonly int _stride;

        public BgraPixelSource(byte[] pixels, int width, int height, int stride)
        {
            if (width <= 0 || height <= 0 || stride < width * 4 || pixels.Length < (long)stride * height)
            {
                throw new ArgumentException("pixel buffer does not match the size");
            }
            _pixels = pixels;
            _stride = stride;
            Width = width;
            Height = height;
        }

        public Guid Format => PixelFormats.Bgra32bpp;

        public int Width { get; }

        public int Height { get; }

        public void CopyPixels(System.Drawing.Rectangle sourceArea, int cbStride, Span<byte> buffer)
        {
            var rowBytes = sourceArea.Width * 4;
            for (int y = 0; y < sourceArea.Height; y++)
            {
                _pixels.AsSpan((sourceArea.Y + y) * _stride + sourceArea.X * 4, rowBytes).CopyTo(buffer.Slice(y * cbStride, rowBytes));
            }
        }
    }
}

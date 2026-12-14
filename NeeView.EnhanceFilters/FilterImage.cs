using System;
using System.Collections.Generic;

namespace NeeView.EnhanceFilters
{
    /// <summary>
    /// 32-bit BGRA image with straight (non-premultiplied) alpha, rows packed (stride = width * 4).
    /// </summary>
    public sealed class FilterImage
    {
        public FilterImage(int width, int height, byte[] pixels)
        {
            if (width <= 0 || height <= 0) throw new ArgumentOutOfRangeException(nameof(width));
            if (pixels.Length < (long)width * height * 4) throw new ArgumentException("pixel buffer too small", nameof(pixels));
            Width = width;
            Height = height;
            Pixels = pixels;
        }

        public int Width { get; }
        public int Height { get; }
        public int Stride => Width * 4;
        public byte[] Pixels { get; }
    }

    /// <summary>
    /// One layer of a filter chain: an effect and its parameter values (missing values use the defaults).
    /// </summary>
    public sealed record class FilterLayer(FilterEffect Effect, IReadOnlyDictionary<string, double>? Parameters = null);

    /// <summary>
    /// A layer of a chain evaluated for given sizes (see <see cref="FilterRunner.EvaluateLayers"/>).
    /// </summary>
    /// <param name="Runs">The layer's //!WHEN holds (true when it has none).</param>
    /// <param name="InputWidth">INPUT_WIDTH of the layer: the size after the layers before it that run.</param>
    public sealed record class FilterLayerEvaluation(FilterLayer Layer, bool Runs, int InputWidth, int InputHeight);
}

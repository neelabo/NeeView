using System.IO;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using ProcessImageSettings = PhotoSauce.MagicScaler.ProcessImageSettings;

namespace NeeView.UnitTest
{
    /// <summary>
    /// Resizing pixels in memory with MagicScaler (used after the enhance filters).
    /// </summary>
    public class BgraPixelSourceTest
    {
        [Fact]
        public void SameAsResizingThroughAnImageFileTest()
        {
            // The result must match resizing the same bitmap read from an image file (an uncompressed TIFF).
            var source = CreateBitmap(97, 61);
            var factory = new MagicScalerBitmapFactory();
            var size = new Size(150, 0);

            var encoder = new TiffBitmapEncoder { Compression = TiffCompressOption.None };
            encoder.Frames.Add(BitmapFrame.Create(source));
            using var tiff = new MemoryStream();
            encoder.Save(tiff);
            var expected = factory.Create(tiff, null, size, new ProcessImageSettings());

            var pixels = Pixels(source);
            var actual = factory.Create(new BgraPixelSource(pixels, source.PixelWidth, source.PixelHeight, source.PixelWidth * 4), size, new ProcessImageSettings());

            Assert.Equal(expected.PixelWidth, actual.PixelWidth);
            Assert.Equal(expected.PixelHeight, actual.PixelHeight);
            var a = Pixels(expected);
            var b = Pixels(actual);
            var maxDiff = a.Zip(b, (x, y) => Math.Abs(x - y)).Max();
            Assert.True(maxDiff <= 1, $"max difference {maxDiff}");
        }

        [Fact]
        public void PartialCopyTest()
        {
            var pixels = Enumerable.Range(0, 4 * 3 * 4).Select(i => (byte)i).ToArray();
            var source = new BgraPixelSource(pixels, 4, 3, 16);
            var buffer = new byte[2 * 2 * 4 + 4];

            // Two pixels of rows 1 and 2, from column 1, into rows of 12 bytes.
            source.CopyPixels(new System.Drawing.Rectangle(1, 1, 2, 2), 12, buffer);

            Assert.Equal(pixels.Skip(16 + 4).Take(8), buffer.Take(8));
            Assert.Equal(pixels.Skip(32 + 4).Take(8), buffer.Skip(12).Take(8));
        }


        private static BitmapSource CreateBitmap(int width, int height)
        {
            var pixels = new byte[width * height * 4];
            for (int y = 0; y < height; y++)
            {
                for (int x = 0; x < width; x++)
                {
                    var i = (y * width + x) * 4;
                    pixels[i + 0] = (byte)(x * 255 / width);
                    pixels[i + 1] = (byte)(y * 255 / height);
                    pixels[i + 2] = (byte)((x + y) % 7 == 0 ? 30 : 200);
                    pixels[i + 3] = 255;
                }
            }
            var bitmap = BitmapSource.Create(width, height, 96, 96, PixelFormats.Bgra32, null, pixels, width * 4);
            bitmap.Freeze();
            return bitmap;
        }

        private static byte[] Pixels(BitmapSource bitmap)
        {
            var bgra = bitmap.Format == PixelFormats.Bgra32 ? bitmap : new FormatConvertedBitmap(bitmap, PixelFormats.Bgra32, null, 0);
            var pixels = new byte[bgra.PixelWidth * bgra.PixelHeight * 4];
            bgra.CopyPixels(pixels, bgra.PixelWidth * 4, 0);
            return pixels;
        }
    }
}

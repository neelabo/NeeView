using NeeView.SuperResolution;
using System.IO;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using ProcessImageSettings = PhotoSauce.MagicScaler.ProcessImageSettings;

namespace NeeView.UnitTest
{
    /// <summary>
    /// Super-resolution integration: NeeView's adapter (decode, conversion, target size, worker) and
    /// the BitmapFactory branch. Needs a Direct3D 11 device (falls back to WARP without a GPU).
    /// </summary>
    [Collection(nameof(SuperResolutionTest))]
    public class SuperResolutionTest : IDisposable
    {
        private const string UpscaleM = "Anime4K/Anime4K_Upscale_CNN_x2_M";

        private static readonly string BundledFolder = Path.Combine(AppContext.BaseDirectory, "Libraries", "Shaders");

        // A valid header, but the pass calls a function that does not exist.
        private const string BrokenFilter = """
            //!NEEVIEW EFFECT
            //!VERSION 1

            //!TEXTURE
            Texture2D INPUT;

            //!TEXTURE
            //!WIDTH INPUT_WIDTH * 2
            //!HEIGHT INPUT_HEIGHT * 2
            Texture2D OUTPUT;

            //!SAMPLER
            //!FILTER LINEAR
            SamplerState sam;

            //!PASS 1
            //!STYLE PS
            //!IN INPUT
            //!OUT OUTPUT

            float4 Pass1(float2 pos)
            {
                return undefined_function(pos);
            }
            """;

        private readonly SuperResolutionService _service;


        public SuperResolutionTest()
        {
            _service = new SuperResolutionService(() => [BundledFolder], null, () => 4_000_000);
            SuperResolutionService.OverrideCurrent(_service);
        }

        public void Dispose()
        {
            SuperResolutionService.OverrideCurrent(null);
            _service.Dispose();
            GC.SuppressFinalize(this);
        }


        [Fact]
        public void BundledFiltersParse()
        {
            var entries = _service.Library.Entries;
            Assert.Equal(23, entries.Count);
            Assert.All(entries, e => Assert.True(e.Effect is not null, $"{e.Id}: {e.Error}"));
        }

        [Fact]
        public void UpscaleMatchesRunnerOutput()
        {
            var png = CreateTestPng(96, 64);
            var config = CreateConfig(UpscaleM);

            var bitmap = _service.TryCreate(new MemoryStream(png), null, new Size(192, 128), config, CancellationToken.None);

            Assert.NotNull(bitmap);
            Assert.Equal(192, bitmap.PixelWidth);
            Assert.Equal(128, bitmap.PixelHeight);

            // Same chain through the library directly: the adapter must not change any pixel.
            var effect = _service.Library.Find(UpscaleM)!.Effect!;
            using var device = SrDevice.Create();
            using var runner = new SrRunner(device, _service.Compiler);
            var expected = runner.Run(Decode(png), 192, 128, [new SrLayer(effect)])!;
            Assert.Equal(expected.Pixels, Pixels(bitmap));
        }

        [Fact]
        public void ModeBHighQualityLandsOnTarget()
        {
            // 1.5x: Upscale VL (x2), then AutoDownscalePre_x2 shrinks to the target; Upscale M is skipped.
            var png = CreateTestPng(80, 60);
            var config = CreateConfig(
                "Anime4K/Anime4K_Clamp_Highlights",
                "Anime4K/Anime4K_Restore_CNN_Soft_VL",
                "Anime4K/Anime4K_Upscale_CNN_x2_VL",
                "Anime4K/Anime4K_AutoDownscalePre_x2",
                "Anime4K/Anime4K_AutoDownscalePre_x4",
                "Anime4K/Anime4K_Upscale_CNN_x2_M");

            var bitmap = _service.TryCreate(new MemoryStream(png), null, new Size(120, 0), config, CancellationToken.None);

            Assert.NotNull(bitmap);
            Assert.Equal(120, bitmap.PixelWidth);
            Assert.Equal(90, bitmap.PixelHeight);
        }

        [Fact]
        public void NotAppliedWhenNotUpscaling()
        {
            var png = CreateTestPng(96, 64);
            var config = CreateConfig(UpscaleM);
            Assert.Null(_service.TryCreate(new MemoryStream(png), null, new Size(96, 64), config, CancellationToken.None));
            Assert.Null(_service.TryCreate(new MemoryStream(png), null, new Size(48, 32), config, CancellationToken.None));
        }

        [Fact]
        public void NotAppliedWhenNoLayerRuns()
        {
            // 1.1x: Anime4K's upscale condition (target > 1.2x) is false.
            var png = CreateTestPng(100, 100);
            var config = CreateConfig(UpscaleM);
            Assert.Null(_service.TryCreate(new MemoryStream(png), null, new Size(110, 110), config, CancellationToken.None));
        }

        [Fact]
        public void MissingFilterIsSkipped()
        {
            var png = CreateTestPng(64, 64);
            Assert.Null(_service.TryCreate(new MemoryStream(png), null, new Size(128, 128), CreateConfig("NoSuch/Filter"), CancellationToken.None));

            var bitmap = _service.TryCreate(new MemoryStream(png), null, new Size(128, 128), CreateConfig("NoSuch/Filter", UpscaleM), CancellationToken.None);
            Assert.NotNull(bitmap);
            Assert.Equal(128, bitmap.PixelWidth);
        }

        [Fact]
        public void CompileErrorIsRememberedUntilRefresh()
        {
            var folder = Directory.CreateTempSubdirectory("NeeView.SuperResolutionTest.");
            try
            {
                File.WriteAllText(Path.Combine(folder.FullName, "Broken.hlsl"), BrokenFilter);
                using var service = new SuperResolutionService(() => [BundledFolder, folder.FullName], null, () => 4_000_000);
                var changes = 0;
                service.CompileErrorsChanged += (s, e) => changes++;
                var entry = service.Library.Find("Broken")!;
                Assert.NotNull(entry.Effect);
                Assert.Null(service.GetError(entry));

                // The broken layer is skipped; the other one still runs.
                var png = CreateTestPng(64, 64);
                var bitmap = service.TryCreate(new MemoryStream(png), null, new Size(128, 128), CreateConfig("Broken", UpscaleM), CancellationToken.None);
                Assert.NotNull(bitmap);
                Assert.Equal(128, bitmap.PixelWidth);
                Assert.Contains("undefined_function", service.GetError(entry));
                Assert.Equal(1, changes);

                // Not compiled again for the next page.
                Assert.Null(service.TryCreate(new MemoryStream(png), null, new Size(128, 128), CreateConfig("Broken"), CancellationToken.None));
                Assert.Equal(1, changes);

                // Refresh forgets the error: the filter is compiled again when it is next run.
                service.Refresh();
                Assert.Null(service.GetError(service.Library.Find("Broken")!));
            }
            finally
            {
                folder.Delete(true);
            }
        }

        [Fact]
        public void BitmapFactoryFitsTargetWithResizeFilter()
        {
            // x2 filter, 1.5x target: MagicScaler fits the filtered image to the target.
            var png = CreateTestPng(80, 60);
            var setting = new BitmapCreateSetting
            {
                Mode = BitmapCreateMode.HighQuality,
                ProcessImageSettings = new ProcessImageSettings(),
                SuperResolution = CreateConfig(UpscaleM),
            };

            var bitmap = new BitmapFactory().CreateBitmapSource(new MemoryStream(png), null, new Size(120, 90), setting, CancellationToken.None);

            Assert.Equal(120, bitmap.PixelWidth);
            Assert.Equal(90, bitmap.PixelHeight);
        }

        [Fact]
        public void BitmapFactoryWithoutResizeFilter()
        {
            var png = CreateTestPng(80, 60);
            var setting = new BitmapCreateSetting { SuperResolution = CreateConfig(UpscaleM) };
            var factory = new BitmapFactory();

            // Applied: the filtered image is returned as is (the view scales it).
            var upscaled = factory.CreateBitmapSource(new MemoryStream(png), null, new Size(120, 90), setting, CancellationToken.None);
            Assert.Equal(160, upscaled.PixelWidth);

            // Not applied (no upscale): decoded at the image's own size, as without the filters.
            var original = factory.CreateBitmapSource(new MemoryStream(png), null, new Size(40, 30), setting, CancellationToken.None);
            Assert.Equal(80, original.PixelWidth);
        }

        [Fact]
        public void ConfigDeepCopiesWithObjectMerge()
        {
            // Effect profiles copy settings with ObjectMerge: layers and parameters must be copied, not shared.
            var source = CreateConfig(UpscaleM, "Anime4K/Anime4K_Clamp_Highlights");
            source.Layers[0].SetParameter("strength", 0.25);
            source.Layers[1].IsEnabled = false;

            var copy = new SuperResolutionConfig();
            ObjectMerge.Merge(copy, source);

            Assert.True(copy.IsEnabled);
            Assert.Equal(2, copy.Layers.Count);
            Assert.NotSame(source.Layers[0], copy.Layers[0]);
            Assert.NotSame(source.Layers[0].Parameters[0], copy.Layers[0].Parameters[0]);
            Assert.Equal(UpscaleM, copy.Layers[0].EffectId);
            Assert.Equal(0.25, copy.Layers[0].GetParameter("strength"));
            Assert.False(copy.Layers[1].IsEnabled);
            Assert.Equal(source.GetEnvironmentHashCode(), copy.GetEnvironmentHashCode());
            Assert.True(source.Equals(copy));

            copy.Layers[0].SetParameter("strength", 0.75);
            Assert.Equal(0.25, source.Layers[0].GetParameter("strength"));
        }

        [Fact]
        public void ParameterChangeRaisesLayersChanged()
        {
            var config = CreateConfig(UpscaleM);
            config.Layers[0].SetParameter("strength", 0.5);
            var changes = 0;
            config.PropertyChanged += (s, e) => { if (e.PropertyName == nameof(SuperResolutionConfig.Layers)) changes++; };

            config.Layers[0].Parameters[0].Value = 0.6;

            Assert.Equal(1, changes);
        }

        [Fact]
        public void TargetSizeKeepsAspectRatio()
        {
            Assert.Equal((300, 200), SuperResolutionService.GetTargetSize(new Size(300, 0), 150, 100));
            Assert.Equal((300, 200), SuperResolutionService.GetTargetSize(new Size(0, 200), 150, 100));
            Assert.Equal((320, 240), SuperResolutionService.GetTargetSize(new Size(320, 240), 150, 100));
        }


        private static SuperResolutionConfig CreateConfig(params string[] ids)
        {
            var config = new SuperResolutionConfig { IsEnabled = true };
            foreach (var id in ids)
            {
                config.Layers.Add(new SuperResolutionLayer { EffectId = id });
            }
            return config;
        }

        private static byte[] CreateTestPng(int width, int height)
        {
            var pixels = new byte[width * height * 4];
            for (int y = 0; y < height; y++)
            {
                for (int x = 0; x < width; x++)
                {
                    var i = (y * width + x) * 4;
                    var line = (x + y) % 9 == 0 || x == width / 2;
                    pixels[i + 0] = line ? (byte)20 : (byte)(x * 255 / width);
                    pixels[i + 1] = line ? (byte)20 : (byte)(y * 255 / height);
                    pixels[i + 2] = line ? (byte)30 : (byte)200;
                    pixels[i + 3] = 255;
                }
            }
            var bitmap = BitmapSource.Create(width, height, 96, 96, PixelFormats.Bgra32, null, pixels, width * 4);
            var encoder = new PngBitmapEncoder();
            encoder.Frames.Add(BitmapFrame.Create(bitmap));
            using var stream = new MemoryStream();
            encoder.Save(stream);
            return stream.ToArray();
        }

        private static SrImage Decode(byte[] png)
        {
            var frame = BitmapDecoder.Create(new MemoryStream(png), BitmapCreateOptions.None, BitmapCacheOption.OnLoad).Frames[0];
            var bgra = new FormatConvertedBitmap(frame, PixelFormats.Bgra32, null, 0);
            return new SrImage(bgra.PixelWidth, bgra.PixelHeight, Pixels(bgra));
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

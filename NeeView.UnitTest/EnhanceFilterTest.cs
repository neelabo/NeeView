using NeeView.EnhanceFilters;
using System.IO;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using ProcessImageSettings = PhotoSauce.MagicScaler.ProcessImageSettings;

namespace NeeView.UnitTest
{
    /// <summary>
    /// Enhance filter integration: NeeView's adapter (decode, conversion, target size, worker) and
    /// the BitmapFactory branch. Needs a Direct3D 11 device (falls back to WARP without a GPU).
    /// </summary>
    [Collection(nameof(EnhanceFilterTest))]
    public class EnhanceFilterTest : IDisposable
    {
        private const string UpscaleM = "Anime4K/Anime4K_Upscale_CNN_x2_M";
        private const string RestoreM = "Anime4K/Anime4K_Restore_CNN_M";

        private static readonly string BundledFolder = Path.Combine(AppContext.BaseDirectory, "Libraries", "EnhanceFilters");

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

        private readonly EnhanceFilterService _service;


        public EnhanceFilterTest()
        {
            _service = new EnhanceFilterService(() => [BundledFolder], null, () => 4_000_000);
            EnhanceFilterService.OverrideCurrent(_service);
        }

        public void Dispose()
        {
            EnhanceFilterService.OverrideCurrent(null);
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
            using var device = GpuDevice.Create();
            using var runner = new FilterRunner(device, _service.Compiler);
            var expected = runner.Run(Decode(png), 192, 128, [new FilterLayer(effect)])!;
            Assert.Equal(expected.Pixels, Pixels(bitmap));
        }

        [Fact]
        public void TexturesAreReusedAcrossRuns()
        {
            // A texture per pass used to be created and released on every run; the released ones were
            // only destroyed later, so memory grew by a whole run per page.
            var effect = _service.Library.Find(UpscaleM)!.Effect!;
            using var device = GpuDevice.Create();
            using var runner = new FilterRunner(device, _service.Compiler);
            var image = Decode(CreateTestPng(96, 64));

            var first = runner.Run(image, 192, 128, [new FilterLayer(effect)])!;
            Assert.True(runner.LastCreatedTextureCount > 0);
            var pooled = runner.PooledTextureCount;
            Assert.Equal(runner.LastCreatedTextureCount, pooled);

            // Same size again: nothing new, and the same result.
            var second = runner.Run(image, 192, 128, [new FilterLayer(effect)])!;
            Assert.Equal(0, runner.LastCreatedTextureCount);
            Assert.Equal(pooled, runner.PooledTextureCount);
            Assert.Equal(first.Pixels, second.Pixels);

            // Another size: the textures of the first size are let go.
            runner.Run(Decode(CreateTestPng(80, 60)), 160, 120, [new FilterLayer(effect)]);
            runner.Run(image, 192, 128, [new FilterLayer(effect)]);
            Assert.True(runner.LastCreatedTextureCount > 0);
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
        public void UpscaleFilterSkippedWhenNotUpscaling()
        {
            // Anime4K's upscale filters have //!WHEN target > 1.2x input.
            var png = CreateTestPng(96, 64);
            var config = CreateConfig(UpscaleM);
            Assert.Null(_service.TryCreate(new MemoryStream(png), null, Size.Empty, config, CancellationToken.None));
            Assert.Null(_service.TryCreate(new MemoryStream(png), null, new Size(96, 64), config, CancellationToken.None));
            Assert.Null(_service.TryCreate(new MemoryStream(png), null, new Size(48, 32), config, CancellationToken.None));
        }

        [Fact]
        public void FilterWithoutConditionRunsAtAnySize()
        {
            // No rule of NeeView's own such as "only when upscaling": a filter without //!WHEN always runs.
            var png = CreateTestPng(96, 64);
            var config = CreateConfig(RestoreM);

            foreach (var size in new[] { Size.Empty, new Size(96, 64), new Size(48, 32), new Size(192, 128) })
            {
                var bitmap = _service.TryCreate(new MemoryStream(png), null, size, config, CancellationToken.None);
                Assert.NotNull(bitmap);
                Assert.Equal(96, bitmap.PixelWidth);
                Assert.Equal(64, bitmap.PixelHeight);
            }
        }

        [Fact]
        public void SelectLayersFollowsConditions()
        {
            var layers = new[]
            {
                "Anime4K/Anime4K_Clamp_Highlights",
                "Anime4K/Anime4K_Restore_CNN_Soft_VL",
                "Anime4K/Anime4K_Upscale_CNN_x2_VL",
                "Anime4K/Anime4K_AutoDownscalePre_x2",
                "Anime4K/Anime4K_AutoDownscalePre_x4",
                "Anime4K/Anime4K_Upscale_CNN_x2_M",
            }.Select(id => new FilterLayer(_service.Library.Find(id)!.Effect!)).ToList();

            string[] Select(int targetWidth, int targetHeight) =>
                FilterRunner.SelectLayers(100, 100, targetWidth, targetHeight, layers).Select(e => Path.GetFileNameWithoutExtension(e.Effect.Path)).ToArray();

            const string clamp = "Anime4K_Clamp_Highlights", restore = "Anime4K_Restore_CNN_Soft_VL", vl = "Anime4K_Upscale_CNN_x2_VL";
            const string pre2 = "Anime4K_AutoDownscalePre_x2", pre4 = "Anime4K_AutoDownscalePre_x4", m = "Anime4K_Upscale_CNN_x2_M";
            Assert.Equal(new[] { clamp, restore }, Select(50, 50));
            Assert.Equal(new[] { clamp, restore }, Select(100, 100));
            Assert.Equal(new[] { clamp, restore, vl, pre2 }, Select(150, 150));
            Assert.Equal(new[] { clamp, restore, vl, pre4, m }, Select(300, 300));
            Assert.Equal(new[] { clamp, restore, vl, m }, Select(400, 400));
        }

        [Fact]
        public void WillRunFollowsConditionsAndPixelLimit()
        {
            var source = new Size(100, 100);
            Assert.False(_service.WillRun(CreateConfig(UpscaleM), new Size(50, 50), source));
            Assert.False(_service.WillRun(CreateConfig(UpscaleM), new Size(100, 100), source));
            Assert.True(_service.WillRun(CreateConfig(UpscaleM), new Size(200, 200), source));
            Assert.True(_service.WillRun(CreateConfig(UpscaleM, RestoreM), new Size(50, 50), source));
            Assert.False(_service.WillRun(new ImageEnhanceFilterConfig { IsEnabled = false, Layers = { new EnhanceFilterLayer { EffectId = RestoreM } } }, new Size(50, 50), source));

            using var limited = new EnhanceFilterService(() => [BundledFolder], null, () => 9_999);
            Assert.False(limited.WillRun(CreateConfig(RestoreM), new Size(200, 200), source));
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
            var folder = Directory.CreateTempSubdirectory("NeeView.EnhanceFilterTest.");
            try
            {
                File.WriteAllText(Path.Combine(folder.FullName, "Broken.hlsl"), BrokenFilter);
                using var service = new EnhanceFilterService(() => [BundledFolder, folder.FullName], null, () => 4_000_000);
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
                ImageEnhanceFilter = CreateConfig(UpscaleM),
            };

            var bitmap = new BitmapFactory().CreateBitmapSource(new MemoryStream(png), null, new Size(120, 90), setting, CancellationToken.None);

            Assert.Equal(120, bitmap.PixelWidth);
            Assert.Equal(90, bitmap.PixelHeight);
        }

        [Fact]
        public void BitmapFactoryWithoutResizeFilter()
        {
            var png = CreateTestPng(80, 60);
            var setting = new BitmapCreateSetting { ImageEnhanceFilter = CreateConfig(UpscaleM) };
            var factory = new BitmapFactory();

            // Applied: the filtered image is returned as is (the view scales it).
            var upscaled = factory.CreateBitmapSource(new MemoryStream(png), null, new Size(120, 90), setting, CancellationToken.None);
            Assert.Equal(160, upscaled.PixelWidth);

            // Not applied (the upscale filter's condition is false): decoded at the image's own size, as without the filters.
            var original = factory.CreateBitmapSource(new MemoryStream(png), null, new Size(40, 30), setting, CancellationToken.None);
            Assert.Equal(80, original.PixelWidth);
        }

        [Fact]
        public void BitmapFactoryAtOwnSize()
        {
            // Shown at the image's own size (an empty size): the filters still decide by their conditions.
            var png = CreateTestPng(80, 60);
            var factory = new BitmapFactory();
            var plain = factory.CreateBitmapSource(new MemoryStream(png), null, Size.Empty, new BitmapCreateSetting(), CancellationToken.None);

            var restored = factory.CreateBitmapSource(new MemoryStream(png), null, Size.Empty, new BitmapCreateSetting { ImageEnhanceFilter = CreateConfig(RestoreM) }, CancellationToken.None);
            Assert.Equal(80, restored.PixelWidth);
            Assert.NotEqual(Pixels(plain), Pixels(restored));

            // Upscale filters only: nothing runs, decoded as usual.
            var upscaleOnly = factory.CreateBitmapSource(new MemoryStream(png), null, Size.Empty, new BitmapCreateSetting { ImageEnhanceFilter = CreateConfig(UpscaleM) }, CancellationToken.None);
            Assert.Equal(Pixels(plain), Pixels(upscaleOnly));
        }

        [Fact]
        public void ConfigDeepCopiesWithObjectMerge()
        {
            // Effect profiles copy settings with ObjectMerge: layers and parameters must be copied, not shared.
            var source = CreateConfig(UpscaleM, "Anime4K/Anime4K_Clamp_Highlights");
            source.Layers[0].SetParameter("strength", 0.25);
            source.Layers[1].IsEnabled = false;

            var copy = new ImageEnhanceFilterConfig();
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
            config.PropertyChanged += (s, e) => { if (e.PropertyName == nameof(ImageEnhanceFilterConfig.Layers)) changes++; };

            config.Layers[0].Parameters[0].Value = 0.6;

            Assert.Equal(1, changes);
        }

        [Fact]
        public void TargetSizeKeepsAspectRatio()
        {
            Assert.Equal((300, 200), EnhanceFilterService.GetTargetSize(new Size(300, 0), 150, 100));
            Assert.Equal((300, 200), EnhanceFilterService.GetTargetSize(new Size(0, 200), 150, 100));
            Assert.Equal((320, 240), EnhanceFilterService.GetTargetSize(new Size(320, 240), 150, 100));
        }


        private static ImageEnhanceFilterConfig CreateConfig(params string[] ids)
        {
            var config = new ImageEnhanceFilterConfig { IsEnabled = true };
            foreach (var id in ids)
            {
                config.Layers.Add(new EnhanceFilterLayer { EffectId = id });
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

        private static FilterImage Decode(byte[] png)
        {
            var frame = BitmapDecoder.Create(new MemoryStream(png), BitmapCreateOptions.None, BitmapCacheOption.OnLoad).Frames[0];
            var bgra = new FormatConvertedBitmap(frame, PixelFormats.Bgra32, null, 0);
            return new FilterImage(bgra.PixelWidth, bgra.PixelHeight, Pixels(bgra));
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

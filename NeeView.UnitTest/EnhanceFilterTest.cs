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
    /// The filters are small ones written by the test: only their sizes and conditions matter,
    /// the filters themselves are not under test.
    /// </summary>
    [Collection(nameof(EnhanceFilterTest))]
    public class EnhanceFilterTest : IDisposable
    {
        // x2, only when upscaling by more than 1.2x.
        private const string Upscale = "Upscale2x";
        // Same size, no condition; changes every pixel so that a run can be seen.
        private const string Invert = "Invert";
        // To the target size, only when the image is larger than the target.
        private const string Shrink = "ShrinkToTarget";

        private static readonly string UpscaleFilter = Filter(
            "TARGET_WIDTH > INPUT_WIDTH * 1.2 && TARGET_HEIGHT > INPUT_HEIGHT * 1.2",
            "INPUT_WIDTH * 2", "INPUT_HEIGHT * 2",
            "return INPUT.SampleLevel(sam, pos, 0);");

        private static readonly string InvertFilter = Filter(
            null,
            "INPUT_WIDTH", "INPUT_HEIGHT",
            "float4 c = INPUT.SampleLevel(sam, pos, 0); return float4(1 - c.rgb, c.a);");

        private static readonly string ShrinkFilter = Filter(
            "TARGET_WIDTH < INPUT_WIDTH && TARGET_HEIGHT < INPUT_HEIGHT",
            "TARGET_WIDTH", "TARGET_HEIGHT",
            "return INPUT.SampleLevel(sam, pos, 0);");

        // A valid header, but the pass calls a function that does not exist.
        private static readonly string BrokenFilter = Filter(
            null,
            "INPUT_WIDTH * 2", "INPUT_HEIGHT * 2",
            "return undefined_function(pos);");

        private readonly string _folder;
        private readonly EnhanceFilterService _service;


        public EnhanceFilterTest()
        {
            _folder = Directory.CreateTempSubdirectory("NeeView.EnhanceFilterTest.").FullName;
            File.WriteAllText(Path.Combine(_folder, Upscale + ".hlsl"), UpscaleFilter);
            File.WriteAllText(Path.Combine(_folder, Invert + ".hlsl"), InvertFilter);
            File.WriteAllText(Path.Combine(_folder, Shrink + ".hlsl"), ShrinkFilter);

            _service = new EnhanceFilterService(() => _folder, null, () => 4_000_000);
            EnhanceFilterService.OverrideCurrent(_service);
        }

        public void Dispose()
        {
            EnhanceFilterService.OverrideCurrent(null);
            _service.Dispose();
            Directory.Delete(_folder, true);
            GC.SuppressFinalize(this);
        }


        [Fact]
        public void UpscaleMatchesRunnerOutputTest()
        {
            var png = CreateTestPng(96, 64);
            var config = Compiled(CreateConfig(Upscale));

            var bitmap = _service.TryCreate(new MemoryStream(png), null, new Size(192, 128), config, CancellationToken.None);

            Assert.NotNull(bitmap);
            Assert.Equal(192, bitmap.PixelWidth);
            Assert.Equal(128, bitmap.PixelHeight);

            // Same chain through the library directly: the adapter must not change any pixel.
            var effect = _service.Library.Find(Upscale)!.Effect!;
            using var device = GpuDevice.Create();
            using var runner = new FilterRunner(device, _service.Compiler);
            var expected = runner.Run(Decode(png), 192, 128, [new FilterLayer(effect)])!;
            Assert.Equal(expected.Pixels, Pixels(bitmap));
        }

        [Fact]
        public void TexturesAreReusedAcrossRunsTest()
        {
            // Textures come from a pool: a second run at the same size creates none, so released textures
            // do not pile up from page to page.
            var effect = _service.Library.Find(Upscale)!.Effect!;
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
        public void ChainLandsOnTargetTest()
        {
            // 1.5x: the x2 upscale overshoots, the shrink fits it to the target, and the second upscale is skipped.
            var png = CreateTestPng(80, 60);
            var config = Compiled(CreateConfig(Invert, Upscale, Shrink, Upscale));

            var bitmap = _service.TryCreate(new MemoryStream(png), null, new Size(120, 0), config, CancellationToken.None);

            Assert.NotNull(bitmap);
            Assert.Equal(120, bitmap.PixelWidth);
            Assert.Equal(90, bitmap.PixelHeight);
        }

        [Fact]
        public void UpscaleFilterSkippedWhenNotUpscalingTest()
        {
            var png = CreateTestPng(96, 64);
            var config = Compiled(CreateConfig(Upscale));
            Assert.Null(_service.TryCreate(new MemoryStream(png), null, Size.Empty, config, CancellationToken.None));
            Assert.Null(_service.TryCreate(new MemoryStream(png), null, new Size(96, 64), config, CancellationToken.None));
            Assert.Null(_service.TryCreate(new MemoryStream(png), null, new Size(48, 32), config, CancellationToken.None));
            // 1.1x: the upscale condition (target > 1.2x) is false.
            Assert.Null(_service.TryCreate(new MemoryStream(png), null, new Size(105, 70), config, CancellationToken.None));
        }

        [Fact]
        public void FilterWithoutConditionRunsAtAnySizeTest()
        {
            // No rule of NeeView's own such as "only when upscaling": a filter without //!WHEN always runs.
            var png = CreateTestPng(96, 64);
            var config = Compiled(CreateConfig(Invert));

            foreach (var size in new[] { Size.Empty, new Size(96, 64), new Size(48, 32), new Size(192, 128) })
            {
                var bitmap = _service.TryCreate(new MemoryStream(png), null, size, config, CancellationToken.None);
                Assert.NotNull(bitmap);
                Assert.Equal(96, bitmap.PixelWidth);
                Assert.Equal(64, bitmap.PixelHeight);
            }
        }

        [Fact]
        public void SelectLayersFollowsConditionsTest()
        {
            var layers = new[] { Invert, Upscale, Shrink, Upscale }
                .Select(id => new FilterLayer(_service.Library.Find(id)!.Effect!)).ToList();

            string[] Select(int targetWidth, int targetHeight) =>
                FilterRunner.SelectLayers(100, 100, targetWidth, targetHeight, layers).Select(e => Path.GetFileNameWithoutExtension(e.Effect.Path)).ToArray();

            Assert.Equal(new[] { Invert, Shrink }, Select(50, 50));
            Assert.Equal(new[] { Invert }, Select(100, 100));
            Assert.Equal(new[] { Invert, Upscale, Shrink }, Select(150, 150));
            // The second upscale sees the size after the first one (200), not the source size (100).
            Assert.Equal(new[] { Invert, Upscale }, Select(220, 220));
            Assert.Equal(new[] { Invert, Upscale, Upscale }, Select(300, 300));
        }

        [Fact]
        public void WillRunFollowsEnabledAndPixelLimitTest()
        {
            // The conditions themselves are covered by SelectLayersFollowsConditionsTest.
            var source = new Size(100, 100);
            Assert.True(_service.WillRun(CreateConfig(Invert), new Size(50, 50), source));
            Assert.False(_service.WillRun(new ImageEnhanceFilterConfig { IsEnabled = false, Layers = { new EnhanceFilterLayer { EffectId = Invert } } }, new Size(50, 50), source));

            using var limited = new EnhanceFilterService(() => _folder, null, () => 9_999);
            Assert.False(limited.WillRun(CreateConfig(Invert), new Size(200, 200), source));
        }

        [Fact]
        public void MissingFilterIsSkippedTest()
        {
            var png = CreateTestPng(64, 64);
            Assert.Null(_service.TryCreate(new MemoryStream(png), null, new Size(128, 128), CreateConfig("NoSuch/Filter"), CancellationToken.None));

            var bitmap = _service.TryCreate(new MemoryStream(png), null, new Size(128, 128), Compiled(CreateConfig("NoSuch/Filter", Upscale)), CancellationToken.None);
            Assert.NotNull(bitmap);
            Assert.Equal(128, bitmap.PixelWidth);
        }

        [Fact]
        public async Task CompileErrorIsRememberedUntilRefreshTest()
        {
            File.WriteAllText(Path.Combine(_folder, "Broken.hlsl"), BrokenFilter);
            using var service = new EnhanceFilterService(() => _folder, null, () => 4_000_000);
            var changes = 0;
            var failed = new List<string>();
            service.CompileErrorsChanged += (s, e) => Interlocked.Increment(ref changes);
            service.CompileFailed += (s, e) => { lock (failed) failed.Add(e.DisplayName); };
            var entry = service.Library.Find("Broken")!;
            Assert.NotNull(entry.Effect);
            Assert.Null(service.GetError(entry));

            var config = CreateConfig("Broken", Upscale);
            await service.RequestCompile(config);
            Assert.Contains("undefined_function", service.GetError(entry));
            Assert.Equal(1, changes);
            Assert.Equal(new[] { "Broken" }, failed);

            // The broken layer is skipped; the other one runs.
            var png = CreateTestPng(64, 64);
            var bitmap = service.TryCreate(new MemoryStream(png), null, new Size(128, 128), config, CancellationToken.None);
            Assert.NotNull(bitmap);
            Assert.Equal(128, bitmap.PixelWidth);

            // Not compiled again.
            await service.RequestCompile(CreateConfig("Broken"));
            Assert.Null(service.TryCreate(new MemoryStream(png), null, new Size(128, 128), CreateConfig("Broken"), CancellationToken.None));
            Assert.Equal(1, changes);

            // Refresh forgets the error: the filter is compiled again when it is next run.
            service.Refresh();
            Assert.Null(service.GetError(service.Library.Find("Broken")!));
        }

        [Fact]
        public void BitmapFactoryFitsTargetWithResizeFilterTest()
        {
            // x2 filter, 1.5x target: MagicScaler fits the filtered image to the target.
            var png = CreateTestPng(80, 60);
            var setting = new BitmapCreateSetting
            {
                Mode = BitmapCreateMode.HighQuality,
                ProcessImageSettings = new ProcessImageSettings(),
                ImageEnhanceFilter = Compiled(CreateConfig(Upscale)),
            };

            var bitmap = new BitmapFactory().CreateBitmapSource(new MemoryStream(png), null, new Size(120, 90), setting, CancellationToken.None);

            Assert.Equal(120, bitmap.PixelWidth);
            Assert.Equal(90, bitmap.PixelHeight);
        }

        [Fact]
        public void BitmapFactoryWithoutResizeFilterTest()
        {
            var png = CreateTestPng(80, 60);
            var setting = new BitmapCreateSetting { ImageEnhanceFilter = Compiled(CreateConfig(Upscale)) };
            var factory = new BitmapFactory();

            // Applied: the filtered image is returned as is (the view scales it).
            var upscaled = factory.CreateBitmapSource(new MemoryStream(png), null, new Size(120, 90), setting, CancellationToken.None);
            Assert.Equal(160, upscaled.PixelWidth);

            // Not applied (the upscale filter's condition is false): decoded at the image's own size, as without the filters.
            var original = factory.CreateBitmapSource(new MemoryStream(png), null, new Size(40, 30), setting, CancellationToken.None);
            Assert.Equal(80, original.PixelWidth);
        }

        [Fact]
        public void BitmapFactoryAtOwnSizeTest()
        {
            // Shown at the image's own size (an empty size): a filter without a condition is still applied.
            var png = CreateTestPng(80, 60);
            var factory = new BitmapFactory();
            var plain = factory.CreateBitmapSource(new MemoryStream(png), null, Size.Empty, new BitmapCreateSetting(), CancellationToken.None);

            var inverted = factory.CreateBitmapSource(new MemoryStream(png), null, Size.Empty, new BitmapCreateSetting { ImageEnhanceFilter = Compiled(CreateConfig(Invert)) }, CancellationToken.None);
            Assert.Equal(80, inverted.PixelWidth);
            Assert.NotEqual(Pixels(plain), Pixels(inverted));
        }

        [Fact]
        public async Task PageIsMadeWithoutFiltersWhileCompilingTest()
        {
            // A page does not wait for a compilation (beyond a short time): it is made without the filters,
            // and made again when the compilation ends (Version changes).
            using var service = new EnhanceFilterService(() => _folder, null, () => 4_000_000) { ReadyWaitTime = TimeSpan.Zero };
            var completed = new List<(bool, bool)>();
            service.CompileCompleted += (s, e) => { lock (completed) completed.Add((e.HasCompiled, e.RemakesPages)); };
            var config = CreateConfig(Invert);
            var png = CreateTestPng(64, 64);
            var version = service.Version;

            Assert.Null(service.TryCreate(new MemoryStream(png), null, Size.Empty, config, CancellationToken.None));

            await service.RequestCompile(config);
            Assert.Equal([(true, true)], completed);
            Assert.NotEqual(version, service.Version);
            var bitmap = service.TryCreate(new MemoryStream(png), null, Size.Empty, config, CancellationToken.None);
            Assert.NotNull(bitmap);

            // The picture remembers the filters it was made with (the effect panel reads them).
            Assert.Equal([service.Library.Find(Invert)!.Effect!], service.GetAppliedEffects(bitmap));
            Assert.Empty(service.GetAppliedEffects(new object()));
        }

        [Fact]
        public async Task CachedFiltersAreWaitedForTest()
        {
            // Filters in the disk cache are ready within the short wait: the first page is made with them,
            // without a notice (nothing was compiled) and without being made again.
            var cache = Path.Combine(_folder, "cache");
            var config = CreateConfig(Invert);
            using (var first = new EnhanceFilterService(() => _folder, cache, () => 4_000_000))
            {
                await first.RequestCompile(config);
            }

            using var service = new EnhanceFilterService(() => _folder, cache, () => 4_000_000);
            var completed = new List<(bool, bool)>();
            service.CompileCompleted += (s, e) => { lock (completed) completed.Add((e.HasCompiled, e.RemakesPages)); };
            var version = service.Version;

            Assert.NotNull(service.TryCreate(new MemoryStream(CreateTestPng(64, 64)), null, Size.Empty, config, CancellationToken.None));
            Assert.Equal(version, service.Version);
            lock (completed) Assert.Equal([(false, false)], completed);
        }

        [Fact]
        public async Task LayerStatesFollowCompileAndConditionsTest()
        {
            using var service = new EnhanceFilterService(() => _folder, null, () => 4_000_000);
            var config = CreateConfig(Invert, Upscale, "NoSuch/Filter", Shrink);
            config.Layers[3].IsEnabled = false;
            var source = new Size(100, 100);

            EnhanceFilterLayerStatus[] Statuses(EnhanceFilterService s, Size size, Size sourceSize) =>
                s.GetLayerStates(config, size, sourceSize).Select(e => e.Status).ToArray();

            // Not compiled (and the filter files not read) yet.
            Assert.Equal([EnhanceFilterLayerStatus.Compiling, EnhanceFilterLayerStatus.Compiling, EnhanceFilterLayerStatus.NotFound, EnhanceFilterLayerStatus.None], Statuses(service, new Size(50, 50), source));

            await service.RequestCompile(config);
            Assert.Equal([EnhanceFilterLayerStatus.Applied, EnhanceFilterLayerStatus.Skipped, EnhanceFilterLayerStatus.NotFound, EnhanceFilterLayerStatus.None], Statuses(service, new Size(50, 50), source));
            Assert.Equal([EnhanceFilterLayerStatus.Applied, EnhanceFilterLayerStatus.Applied, EnhanceFilterLayerStatus.NotFound, EnhanceFilterLayerStatus.None], Statuses(service, new Size(200, 200), source));
            Assert.Equal([EnhanceFilterLayerStatus.Ready, EnhanceFilterLayerStatus.Ready, EnhanceFilterLayerStatus.NotFound, EnhanceFilterLayerStatus.None], Statuses(service, Size.Empty, Size.Empty));

            // As the picture on screen was made: a picture made without a filter does not show it as applied.
            // Everything is compiled: the page is being made again (e.g. a layer was just turned on).
            var invert = service.Library.Find(Invert)!.Effect!;
            Assert.Equal([EnhanceFilterLayerStatus.Processing, EnhanceFilterLayerStatus.Processing, EnhanceFilterLayerStatus.NotFound, EnhanceFilterLayerStatus.None],
                service.GetLayerStates(config, new Size(200, 200), source, []).Select(e => e.Status));
            Assert.Equal([EnhanceFilterLayerStatus.Applied, EnhanceFilterLayerStatus.Processing, EnhanceFilterLayerStatus.NotFound, EnhanceFilterLayerStatus.None],
                service.GetLayerStates(config, new Size(200, 200), source, [invert]).Select(e => e.Status));

            // Another filter of the chain is not compiled yet (here: not even started): the page waits for it.
            using var partly = new EnhanceFilterService(() => _folder, null, () => 4_000_000);
            await partly.RequestCompile(CreateConfig(Invert));
            Assert.Equal([EnhanceFilterLayerStatus.Waiting, EnhanceFilterLayerStatus.Compiling, EnhanceFilterLayerStatus.NotFound, EnhanceFilterLayerStatus.None],
                partly.GetLayerStates(config, new Size(200, 200), source, []).Select(e => e.Status));

            // The condition and the sizes it was evaluated with, for the effect panel.
            var skipped = service.GetLayerStates(config, new Size(50, 50), source)[1];
            Assert.Equal("TARGET_WIDTH > INPUT_WIDTH * 1.2 && TARGET_HEIGHT > INPUT_HEIGHT * 1.2", skipped.Condition);
            Assert.Equal((100, 50), (skipped.InputWidth, skipped.TargetWidth));

            using var limited = new EnhanceFilterService(() => _folder, null, () => 9_999);
            await limited.RequestCompile(config);
            Assert.Equal([EnhanceFilterLayerStatus.TooLarge, EnhanceFilterLayerStatus.TooLarge, EnhanceFilterLayerStatus.NotFound, EnhanceFilterLayerStatus.None], Statuses(limited, new Size(200, 200), source));
        }

        [Fact]
        public void TargetSizeKeepsAspectRatioTest()
        {
            Assert.Equal((300, 200), EnhanceFilterService.GetTargetSize(new Size(300, 0), 150, 100));
            Assert.Equal((300, 200), EnhanceFilterService.GetTargetSize(new Size(0, 200), 150, 100));
            Assert.Equal((320, 240), EnhanceFilterService.GetTargetSize(new Size(320, 240), 150, 100));
        }


        /// <summary>
        /// A one-pass filter: OUTPUT is <paramref name="width"/> x <paramref name="height"/>, and
        /// <paramref name="body"/> computes each pixel from INPUT.
        /// </summary>
        private static string Filter(string? when, string width, string height, string body) => $$"""
            //!NEEVIEW EFFECT
            //!VERSION 1
            {{(when is null ? "" : "//!WHEN " + when)}}

            //!TEXTURE
            Texture2D INPUT;

            //!TEXTURE
            //!WIDTH {{width}}
            //!HEIGHT {{height}}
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
                {{body}}
            }
            """;

        /// <summary>
        /// Compiles the filters of the settings with the test's service, as the application does when they are chosen.
        /// </summary>
        private ImageEnhanceFilterConfig Compiled(ImageEnhanceFilterConfig config)
        {
            _service.RequestCompile(config).Wait();
            return config;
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

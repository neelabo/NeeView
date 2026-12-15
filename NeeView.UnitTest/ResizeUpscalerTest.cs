namespace NeeView.UnitTest
{
    public class ResizeUpscalerTest
    {
        [Fact]
        public void EveryUpscalerHasABundledModel()
        {
            foreach (var kind in Enum.GetValues<ResizeUpscaler>())
            {
                if (kind == ResizeUpscaler.None) continue;

                var model = new FileInfo(ResizeUpscaleFilter.ModelPath(kind));
                Assert.True(model.Exists && model.Length > 0, model.FullName);
            }
        }

        [Fact]
        public void UpscalingIsOptInAndInvalidatesResizeCache()
        {
            var filter = new ImageResizeFilterConfig();
            Assert.Equal(ResizeUpscaler.None, filter.Upscaler);
            var before = filter.GetEnvironmentHashCode();
            filter.Upscaler = ResizeUpscaler.ACNet;
            Assert.NotEqual(before, filter.GetEnvironmentHashCode());
            Assert.NotEqual(new ImageResizeFilterConfig(), filter);
            filter.Upscaler = ResizeUpscaler.None;
            Assert.Equal(before, filter.GetEnvironmentHashCode());
        }

        [Theory]
        [InlineData(540, 720, 810, 1080, true)]
        [InlineData(540, 720, 540, 720, false)]
        [InlineData(540, 720, 270, 360, false)]
        [InlineData(540, 720, 810, 720, false)]
        [InlineData(0, 720, 810, 1080, false)]
        [InlineData(2000, 2000, 4096, 4096, true)]
        [InlineData(2000, 2001, 4096, 4096, false)]
        [InlineData(1000, 1000, 65536, 65536, false)]
        public void OnlyUpscaleWithinBudget(int w, int h, int tw, int th, bool expected)
        {
            Assert.Equal(expected, ResizeUpscaleFilter.CanUpscale(w, h, tw, th));
        }

        [Theory]
        [InlineData(-1, -1)]
        [InlineData(1, 0)]
        [InlineData(2, 1)]
        public void TileUsesNeighboursAndRepeatsBoundaryPixels(int x, int y)
        {
            if (!OperatingSystem.IsWindowsVersionAtLeast(10, 0, 19041)) return;

            var pixels = Enumerable.Range(0, 3 * 2 * 3).Select(i => (byte)i).ToArray();
            var tile = new byte[4 * 4 * 3];
            WinMlUpscaler.CopyTile(pixels, 3, 2, x, y, tile, 4);
            for (int i = 0; i < tile.Length; i++)
            {
                int row = Math.Clamp(y + i / 12, 0, 1);
                int col = Math.Clamp(x + i / 3 % 4, 0, 2);
                Assert.Equal(pixels[(row * 3 + col) * 3 + i % 3], tile[i]);
            }
        }
    }
}

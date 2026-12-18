using System.Text.Json;

namespace NeeView.UnitTest
{
    /// <summary>
    /// Enhance filter settings as part of an effect profile: Store/Restore and loading a profile saved without them.
    /// </summary>
    public class EffectProfileEnhanceFilterTest
    {
        private const string Upscale = "Demo/Upscale_x2";
        private const string Denoise = "Demo/Denoise";



        [Fact]
        public void StoreAndRestoreDeepCopyTest()
        {
            var source = new Config();
            SetLayers(source.ImageEnhanceFilter);

            var profile = new EffectProfile(1) { Name = "Test" };
            profile.Store(source);

            var target = new Config();
            profile.Restore(target);

            AssertLayers(profile.ImageEnhanceFilter);
            AssertLayers(target.ImageEnhanceFilter);
            Assert.True(source.ImageEnhanceFilter.Equals(target.ImageEnhanceFilter));
            Assert.Equal(source.ImageEnhanceFilter.GetEnvironmentHashCode(), target.ImageEnhanceFilter.GetEnvironmentHashCode());
            AssertNotShared(source.ImageEnhanceFilter, profile.ImageEnhanceFilter);
            AssertNotShared(profile.ImageEnhanceFilter, target.ImageEnhanceFilter);

            // Changing one side must not change the others.
            target.ImageEnhanceFilter.Layers[0].SetParameter("strength", 0.75);
            target.ImageEnhanceFilter.Layers[1].IsEnabled = true;
            source.ImageEnhanceFilter.Layers.RemoveAt(1);

            AssertLayers(profile.ImageEnhanceFilter);
        }

        [Fact]
        public void OldProfileWithoutEnhanceFilterTest()
        {
            var json = """{ "Id": 1, "Name": "Old", "ImageTrim": { "IsEnabled": true } }""";

            var result = JsonSerializer.Deserialize<EffectProfile>(json, UserSettingTools.GetDeserializeOptions());

            Assert.NotNull(result);
            Assert.True(result.ImageTrim.IsEnabled);
            Assert.True(result.ImageEnhanceFilter.Equals(new ImageEnhanceFilterConfig()));
        }


        /// <summary>
        /// Enabled, two layers: the first has a parameter, the second is disabled.
        /// </summary>
        private static void SetLayers(ImageEnhanceFilterConfig config)
        {
            config.IsEnabled = true;

            var first = new EnhanceFilterLayer { EffectId = Upscale };
            first.SetParameter("strength", 0.25);
            config.Layers.Add(first);
            config.Layers.Add(new EnhanceFilterLayer { EffectId = Denoise, IsEnabled = false });
        }

        private static void AssertLayers(ImageEnhanceFilterConfig config)
        {
            Assert.True(config.IsEnabled);
            Assert.Equal([Upscale, Denoise], config.Layers.Select(e => e.EffectId));
            Assert.Equal([true, false], config.Layers.Select(e => e.IsEnabled));
            Assert.Equal(0.25, Assert.Single(config.Layers[0].Parameters).Value);
            Assert.Equal(0.25, config.Layers[0].GetParameter("strength"));
            Assert.Empty(config.Layers[1].Parameters);
        }

        private static void AssertNotShared(ImageEnhanceFilterConfig a, ImageEnhanceFilterConfig b)
        {
            Assert.NotSame(a.Layers, b.Layers);
            Assert.NotSame(a.Layers[0], b.Layers[0]);
            Assert.NotSame(a.Layers[1], b.Layers[1]);
            Assert.NotSame(a.Layers[0].Parameters, b.Layers[0].Parameters);
            Assert.NotSame(a.Layers[0].Parameters[0], b.Layers[0].Parameters[0]);
        }
    }
}

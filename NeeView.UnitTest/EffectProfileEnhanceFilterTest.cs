using System.Text.Json;
using Xunit.Abstractions;

namespace NeeView.UnitTest
{
    /// <summary>
    /// Enhance filter settings as part of an effect profile: Store/Restore, saving and comparison.
    /// </summary>
    public class EffectProfileEnhanceFilterTest
    {
        private const string UpscaleM = "Anime4K/Anime4K_Upscale_CNN_x2_M";
        private const string ClampHighlights = "Anime4K/Anime4K_Clamp_Highlights";

        private readonly ITestOutputHelper _output;


        public EffectProfileEnhanceFilterTest(ITestOutputHelper output)
        {
            _output = output;
        }


        [Fact]
        public void StoreAndRestoreDeepCopy()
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
            AssertNotShared(source.ImageEnhanceFilter, profile.ImageEnhanceFilter);
            AssertNotShared(profile.ImageEnhanceFilter, target.ImageEnhanceFilter);

            // Changing one side must not change the others.
            target.ImageEnhanceFilter.Layers[0].SetParameter("strength", 0.75);
            target.ImageEnhanceFilter.Layers[1].IsEnabled = true;
            source.ImageEnhanceFilter.Layers.RemoveAt(1);

            AssertLayers(profile.ImageEnhanceFilter);
        }

        [Fact]
        public void JsonRoundTrip()
        {
            var profile = CreateProfile();

            var json = JsonSerializer.Serialize(profile, UserSettingTools.GetSerializeOptions());
            _output.WriteLine(json);
            var result = JsonSerializer.Deserialize<EffectProfile>(json, UserSettingTools.GetDeserializeOptions());

            Assert.NotNull(result);
            AssertLayers(result.ImageEnhanceFilter);
            Assert.True(profile.ValueEquals(result));
        }

        [Fact]
        public void DefaultIsNotWritten()
        {
            // The DiffJsonConverter is only registered when save data is trimmed (the default).
            Assert.True(AppSettings.Current.TrimSaveData);

            var profile = new EffectProfile(1) { Name = "Test" };

            var json = JsonSerializer.Serialize(profile, UserSettingTools.GetSerializeOptions());
            _output.WriteLine(json);

            Assert.DoesNotContain(nameof(EffectProfile.ImageEnhanceFilter), json);
        }

        [Fact]
        public void OldProfileWithoutEnhanceFilter()
        {
            var json = """{ "Id": 1, "Name": "Old", "ImageTrim": { "IsEnabled": true } }""";

            var result = JsonSerializer.Deserialize<EffectProfile>(json, UserSettingTools.GetDeserializeOptions());

            Assert.NotNull(result);
            Assert.True(result.ImageTrim.IsEnabled);
            Assert.True(result.ImageEnhanceFilter.Equals(new ImageEnhanceFilterConfig()));
        }

        [Fact]
        public void ValueEqualsComparesParameterValues()
        {
            var a = CreateProfile();
            var b = CreateProfile();
            var comparer = new EffectProfileEqualityComparer();

            Assert.True(a.ValueEquals(b));
            Assert.Equal(comparer.GetHashCode(a), comparer.GetHashCode(b));

            b.ImageEnhanceFilter.Layers[0].SetParameter("strength", 0.75);

            Assert.False(a.ValueEquals(b));
        }


        private static EffectProfile CreateProfile()
        {
            var profile = new EffectProfile(1) { Name = "Test" };
            SetLayers(profile.ImageEnhanceFilter);
            return profile;
        }

        /// <summary>
        /// Enabled, two layers: the first has a parameter, the second is disabled.
        /// </summary>
        private static void SetLayers(ImageEnhanceFilterConfig config)
        {
            config.IsEnabled = true;

            var first = new EnhanceFilterLayer { EffectId = UpscaleM };
            first.SetParameter("strength", 0.25);
            config.Layers.Add(first);
            config.Layers.Add(new EnhanceFilterLayer { EffectId = ClampHighlights, IsEnabled = false });
        }

        private static void AssertLayers(ImageEnhanceFilterConfig config)
        {
            Assert.True(config.IsEnabled);
            Assert.Equal([UpscaleM, ClampHighlights], config.Layers.Select(e => e.EffectId));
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

using System.Text.Json;
using Xunit.Abstractions;

namespace NeeView.UnitTest
{
    /// <summary>
    /// Super-resolution settings as part of an effect profile: Store/Restore, saving and comparison.
    /// </summary>
    public class EffectProfileSuperResolutionTest
    {
        private const string UpscaleM = "Anime4K/Anime4K_Upscale_CNN_x2_M";
        private const string ClampHighlights = "Anime4K/Anime4K_Clamp_Highlights";

        private readonly ITestOutputHelper _output;


        public EffectProfileSuperResolutionTest(ITestOutputHelper output)
        {
            _output = output;
        }


        [Fact]
        public void StoreAndRestoreDeepCopy()
        {
            var source = new Config();
            SetLayers(source.SuperResolution);

            var profile = new EffectProfile(1) { Name = "Test" };
            profile.Store(source);

            var target = new Config();
            profile.Restore(target);

            AssertLayers(profile.SuperResolution);
            AssertLayers(target.SuperResolution);
            Assert.True(source.SuperResolution.Equals(target.SuperResolution));
            AssertNotShared(source.SuperResolution, profile.SuperResolution);
            AssertNotShared(profile.SuperResolution, target.SuperResolution);

            // Changing one side must not change the others.
            target.SuperResolution.Layers[0].SetParameter("strength", 0.75);
            target.SuperResolution.Layers[1].IsEnabled = true;
            source.SuperResolution.Layers.RemoveAt(1);

            AssertLayers(profile.SuperResolution);
        }

        [Fact]
        public void JsonRoundTrip()
        {
            var profile = CreateProfile();

            var json = JsonSerializer.Serialize(profile, UserSettingTools.GetSerializeOptions());
            _output.WriteLine(json);
            var result = JsonSerializer.Deserialize<EffectProfile>(json, UserSettingTools.GetDeserializeOptions());

            Assert.NotNull(result);
            AssertLayers(result.SuperResolution);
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

            Assert.DoesNotContain(nameof(EffectProfile.SuperResolution), json);
        }

        [Fact]
        public void OldProfileWithoutSuperResolution()
        {
            var json = """{ "Id": 1, "Name": "Old", "ImageTrim": { "IsEnabled": true } }""";

            var result = JsonSerializer.Deserialize<EffectProfile>(json, UserSettingTools.GetDeserializeOptions());

            Assert.NotNull(result);
            Assert.True(result.ImageTrim.IsEnabled);
            Assert.True(result.SuperResolution.Equals(new SuperResolutionConfig()));
        }

        [Fact]
        public void ValueEqualsComparesParameterValues()
        {
            var a = CreateProfile();
            var b = CreateProfile();
            var comparer = new EffectProfileEqualityComparer();

            Assert.True(a.ValueEquals(b));
            Assert.Equal(comparer.GetHashCode(a), comparer.GetHashCode(b));

            b.SuperResolution.Layers[0].SetParameter("strength", 0.75);

            Assert.False(a.ValueEquals(b));
        }


        private static EffectProfile CreateProfile()
        {
            var profile = new EffectProfile(1) { Name = "Test" };
            SetLayers(profile.SuperResolution);
            return profile;
        }

        /// <summary>
        /// Enabled, two layers: the first has a parameter, the second is disabled.
        /// </summary>
        private static void SetLayers(SuperResolutionConfig config)
        {
            config.IsEnabled = true;

            var first = new SuperResolutionLayer { EffectId = UpscaleM };
            first.SetParameter("strength", 0.25);
            config.Layers.Add(first);
            config.Layers.Add(new SuperResolutionLayer { EffectId = ClampHighlights, IsEnabled = false });
        }

        private static void AssertLayers(SuperResolutionConfig config)
        {
            Assert.True(config.IsEnabled);
            Assert.Equal([UpscaleM, ClampHighlights], config.Layers.Select(e => e.EffectId));
            Assert.Equal([true, false], config.Layers.Select(e => e.IsEnabled));
            Assert.Equal(0.25, Assert.Single(config.Layers[0].Parameters).Value);
            Assert.Equal(0.25, config.Layers[0].GetParameter("strength"));
            Assert.Empty(config.Layers[1].Parameters);
        }

        private static void AssertNotShared(SuperResolutionConfig a, SuperResolutionConfig b)
        {
            Assert.NotSame(a.Layers, b.Layers);
            Assert.NotSame(a.Layers[0], b.Layers[0]);
            Assert.NotSame(a.Layers[1], b.Layers[1]);
            Assert.NotSame(a.Layers[0].Parameters, b.Layers[0].Parameters);
            Assert.NotSame(a.Layers[0].Parameters[0], b.Layers[0].Parameters[0]);
        }
    }
}

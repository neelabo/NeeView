namespace NeeView.UnitTest
{
    /// <summary>
    /// Change notification of <see cref="ImageEnhanceFilterConfig"/>.
    /// </summary>
    public class EnhanceFilterConfigTest
    {
        [Fact]
        public void ParameterChangeRaisesLayersChangedTest()
        {
            var config = CreateConfig("a");
            config.Layers[0].SetParameter("strength", 0.5);
            var count = 0;
            config.PropertyChanged += (s, e) =>
            {
                if (e.PropertyName == nameof(ImageEnhanceFilterConfig.Layers)) count++;
            };

            config.Layers[0].Parameters[0].Value = 0.6;

            Assert.Equal(1, count);
        }


        private static ImageEnhanceFilterConfig CreateConfig(params string[] effectIds)
        {
            var config = new ImageEnhanceFilterConfig();
            foreach (var id in effectIds)
            {
                config.CreateNew()!.EffectId = id;
            }
            return config;
        }
    }
}

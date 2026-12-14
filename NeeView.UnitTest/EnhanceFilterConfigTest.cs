namespace NeeView.UnitTest
{
    /// <summary>
    /// Layer collection operations and change notification of <see cref="ImageEnhanceFilterConfig"/>.
    /// </summary>
    public class EnhanceFilterConfigTest
    {
        [Fact]
        public void LayerOperationsTest()
        {
            // New layers are added at the end, enabled and without a filter, up to the limit.
            var config = new ImageEnhanceFilterConfig();
            for (int i = 0; i < ImageEnhanceFilterConfig.MaxLayerCount; i++)
            {
                Assert.True(config.CanCreateNew());
                var layer = config.CreateNew();
                Assert.Same(layer, config.Layers[^1]);
            }
            Assert.True(config.Layers[^1].IsEnabled);
            Assert.Equal("", config.Layers[^1].EffectId);
            Assert.False(config.CanCreateNew());
            Assert.Null(config.CreateNew());
            Assert.Equal(ImageEnhanceFilterConfig.MaxLayerCount, config.Layers.Count);

            // Moving stops at both ends.
            config = CreateConfig("a", "b", "c");
            var (a, c) = (config.Layers[0], config.Layers[2]);
            Assert.False(config.CanMoveUp(a));
            Assert.False(config.CanMoveDown(c));
            config.MoveUp(a);
            config.MoveDown(c);
            AssertOrder(config, "a", "b", "c");
            config.MoveUp(c);
            config.MoveDown(a);
            AssertOrder(config, "c", "a", "b");

            // Deleting down to no layer; a layer no longer in the list cannot be deleted.
            foreach (var layer in config.Layers.ToList())
            {
                Assert.True(config.CanDelete(layer));
                config.Delete(layer);
            }
            Assert.Empty(config.Layers);
            Assert.False(config.CanDelete(a));
            config.Delete(a);
            Assert.Empty(config.Layers);
        }

        [Fact]
        public void EqualLayersAreToldApartByInstanceTest()
        {
            // Two new layers are equal by value; the operations must act on the given one.
            var config = new ImageEnhanceFilterConfig();
            var first = config.CreateNew()!;
            var second = config.CreateNew()!;

            Assert.False(config.CanMoveUp(first));
            Assert.True(config.CanMoveUp(second));
            Assert.False(config.CanMoveDown(second));

            config.MoveUp(second);
            Assert.Same(second, config.Layers[0]);
            Assert.Same(first, config.Layers[1]);

            config.Delete(first);
            Assert.Same(second, Assert.Single(config.Layers));
        }

        [Fact]
        public void LayerOperationsRaiseLayersChangedTest()
        {
            var config = CreateConfig("a", "b");
            var count = 0;
            config.PropertyChanged += (s, e) =>
            {
                if (e.PropertyName == nameof(ImageEnhanceFilterConfig.Layers)) count++;
            };

            config.MoveDown(config.Layers[0]);
            Assert.Equal(1, count);

            var layer = config.CreateNew()!;
            Assert.Equal(2, count);

            layer.EffectId = "c";
            Assert.Equal(3, count);

            config.Delete(layer);
            Assert.Equal(4, count);
        }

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

        private static void AssertOrder(ImageEnhanceFilterConfig config, params string[] effectIds)
        {
            Assert.Equal(effectIds, config.Layers.Select(e => e.EffectId));
        }
    }
}

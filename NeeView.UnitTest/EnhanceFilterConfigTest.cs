namespace NeeView.UnitTest
{
    /// <summary>
    /// Layer collection operations of <see cref="ImageEnhanceFilterConfig"/>.
    /// </summary>
    public class EnhanceFilterConfigTest
    {
        [Fact]
        public void CreateNewAddsAtTheEnd()
        {
            var config = new ImageEnhanceFilterConfig();

            var first = config.CreateNew();
            var second = config.CreateNew();

            Assert.NotNull(first);
            Assert.NotNull(second);
            Assert.Equal(2, config.Layers.Count);
            Assert.Same(first, config.Layers[0]);
            Assert.Same(second, config.Layers[1]);
            Assert.True(second.IsEnabled);
            Assert.Equal("", second.EffectId);
        }

        [Fact]
        public void CreateNewStopsAtTheLimit()
        {
            var config = new ImageEnhanceFilterConfig();
            for (int i = 0; i < ImageEnhanceFilterConfig.MaxLayerCount; i++)
            {
                Assert.True(config.CanCreateNew());
                Assert.NotNull(config.CreateNew());
            }

            Assert.Equal(10, config.Layers.Count);
            Assert.False(config.CanCreateNew());
            Assert.Null(config.CreateNew());
            Assert.Equal(10, config.Layers.Count);
        }

        [Fact]
        public void MoveStopsAtBothEnds()
        {
            var config = CreateConfig("a", "b", "c");
            var (a, b, c) = (config.Layers[0], config.Layers[1], config.Layers[2]);

            Assert.False(config.CanMoveUp(a));
            Assert.True(config.CanMoveDown(a));
            Assert.True(config.CanMoveUp(c));
            Assert.False(config.CanMoveDown(c));

            config.MoveUp(a);
            config.MoveDown(c);
            AssertOrder(config, "a", "b", "c");

            config.MoveUp(c);
            AssertOrder(config, "a", "c", "b");

            config.MoveDown(a);
            AssertOrder(config, "c", "a", "b");
        }

        [Fact]
        public void DeleteDownToNoLayer()
        {
            var config = CreateConfig("a", "b");
            var (a, b) = (config.Layers[0], config.Layers[1]);

            Assert.True(config.CanDelete(a));
            config.Delete(a);
            AssertOrder(config, "b");

            Assert.True(config.CanDelete(b));
            config.Delete(b);
            Assert.Empty(config.Layers);

            Assert.False(config.CanDelete(b));
            config.Delete(b);
            Assert.Empty(config.Layers);
        }

        [Fact]
        public void EqualLayersAreToldApartByInstance()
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
        public void LayerOperationsRaiseLayersChanged()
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

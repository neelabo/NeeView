using NeeView.SuperResolution;

namespace NeeView.UnitTest
{
    /// <summary>
    /// The filter menu of a super-resolution layer: a submenu per folder, as in Magpie.
    /// </summary>
    public class SuperResolutionFilterMenuTest
    {
        [Fact]
        public void FoldersFirstThenFilesSortedByName()
        {
            var menu = Build(null, "Lanczos", "CuNNy/CuNNy-8x32-NVL", "Anime4K/Anime4K_Upscale_CNN_x2_M", "Bicubic", "Anime4K/Anime4K_Clamp_Highlights", "CuNNy/CuNNy-4x16-NVL");

            Assert.Equal(new[] { "Anime4K", "CuNNy", "Bicubic", "Lanczos" }, menu.Select(e => e.Name));
            Assert.True(menu[0].IsFolder);
            Assert.True(menu[1].IsFolder);
            Assert.False(menu[2].IsFolder);
            Assert.Null(menu[0].Id);
            Assert.Equal("Bicubic", menu[2].Id);

            Assert.Equal(new[] { "Anime4K_Clamp_Highlights", "Anime4K_Upscale_CNN_x2_M" }, menu[0].Children!.Select(e => e.Name));
            Assert.Equal(new[] { "CuNNy/CuNNy-4x16-NVL", "CuNNy/CuNNy-8x32-NVL" }, menu[1].Children!.Select(e => e.Id));
        }

        [Fact]
        public void NestedFoldersAndCaseInsensitiveGrouping()
        {
            var menu = Build(null, "FSR/Sub/FSR_EASU", "FSR/FSR_RCAS", "fsr/Extra");

            var fsr = Assert.Single(menu);
            Assert.Equal("FSR", fsr.Name);
            Assert.Equal(new[] { "Sub", "Extra", "FSR_RCAS" }, fsr.Children!.Select(e => e.Name));
            var easu = Assert.Single(fsr.Children![0].Children!);
            Assert.Equal("FSR/Sub/FSR_EASU", easu.Id);
        }

        [Fact]
        public void SelectedFilterIsCheckedAndCommandSelects()
        {
            string? selected = null;
            var menu = SuperResolutionFilterNode.Build(Items("Anime4K/Anime4K_Upscale_CNN_x2_M", "Bicubic"), "anime4k/anime4k_upscale_cnn_x2_m",
                id => selected = id, StringComparer.OrdinalIgnoreCase);

            var upscale = menu[0].Children![0];
            Assert.True(upscale.IsChecked);
            Assert.False(menu[0].IsChecked);
            Assert.False(menu[1].IsChecked);

            menu[1].SelectCommand!.Execute(null);
            Assert.Equal("Bicubic", selected);
            Assert.Null(menu[0].SelectCommand);
        }


        private static List<SuperResolutionFilterNode> Build(string? selectedId, params string[] ids)
        {
            return SuperResolutionFilterNode.Build(Items(ids), selectedId, id => { }, StringComparer.OrdinalIgnoreCase);
        }

        private static List<SuperResolutionFilterItem> Items(params string[] ids)
        {
            // Without an effect, the name shown is the file name.
            return ids.Select(id => SuperResolutionFilterItem.Create(new SrEffectEntry(id, id + ".hlsl", "", DateTime.MinValue, 0, null, null), false)).ToList();
        }
    }
}

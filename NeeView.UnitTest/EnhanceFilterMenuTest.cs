using NeeView.EnhanceFilters;

namespace NeeView.UnitTest
{
    /// <summary>
    /// The filter menu of an enhance filter layer: a submenu per folder.
    /// </summary>
    public class EnhanceFilterMenuTest
    {
        [Fact]
        public void FoldersFirstThenFilesSortedByName()
        {
            var menu = Build(null, "Lanczos", "Extra/Filter-8x32", "Anime4K/Anime4K_Upscale_CNN_x2_M", "Bicubic", "Anime4K/Anime4K_Clamp_Highlights", "Extra/Filter-4x16");

            Assert.Equal(new[] { "Anime4K", "Extra", "Bicubic", "Lanczos" }, menu.Select(e => e.Name));
            Assert.True(menu[0].IsFolder);
            Assert.True(menu[1].IsFolder);
            Assert.False(menu[2].IsFolder);
            Assert.Null(menu[0].Id);
            Assert.Equal("Bicubic", menu[2].Id);

            Assert.Equal(new[] { "Anime4K_Clamp_Highlights", "Anime4K_Upscale_CNN_x2_M" }, menu[0].Children!.Select(e => e.Name));
            Assert.Equal(new[] { "Extra/Filter-4x16", "Extra/Filter-8x32" }, menu[1].Children!.Select(e => e.Id));
        }

        [Fact]
        public void NestedFoldersAndCaseInsensitiveGrouping()
        {
            var menu = Build(null, "Group/Sub/Filter_A", "Group/Filter_C", "group/Filter_B");

            var group = Assert.Single(menu);
            Assert.Equal("Group", group.Name);
            Assert.Equal(new[] { "Sub", "Filter_B", "Filter_C" }, group.Children!.Select(e => e.Name));
            var nested = Assert.Single(group.Children![0].Children!);
            Assert.Equal("Group/Sub/Filter_A", nested.Id);
        }

        [Fact]
        public void SelectedFilterIsCheckedAndCommandSelects()
        {
            string? selected = null;
            var menu = EnhanceFilterMenuNode.Build(Items("Anime4K/Anime4K_Upscale_CNN_x2_M", "Bicubic"), "anime4k/anime4k_upscale_cnn_x2_m",
                id => selected = id, StringComparer.OrdinalIgnoreCase);

            var upscale = menu[0].Children![0];
            Assert.True(upscale.IsChecked);
            Assert.False(menu[0].IsChecked);
            Assert.False(menu[1].IsChecked);

            menu[1].SelectCommand!.Execute(null);
            Assert.Equal("Bicubic", selected);
            Assert.Null(menu[0].SelectCommand);
        }


        private static List<EnhanceFilterMenuNode> Build(string? selectedId, params string[] ids)
        {
            return EnhanceFilterMenuNode.Build(Items(ids), selectedId, id => { }, StringComparer.OrdinalIgnoreCase);
        }

        private static List<EnhanceFilterChoice> Items(params string[] ids)
        {
            // Without an effect, the name shown is the file name.
            return ids.Select(id => EnhanceFilterChoice.Create(new FilterEntry(id, id + ".hlsl", "", DateTime.MinValue, 0, null, null), false)).ToList();
        }
    }
}

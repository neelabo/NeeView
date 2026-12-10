using NeeView.Properties;
using System.Windows.Data;


namespace NeeView
{
    public class SetSortModePixelCountCommand : CommandElement
    {
        public SetSortModePixelCountCommand()
        {
            this.Group = TextResources.GetString("CommandGroup.PageOrder");
            this.IsShowMessage = true;
        }

        public override BindingBase CreateIsCheckedBinding()
        {
            return BindingGenerator.SortMode(PageSortMode.PixelCount);
        }

        public override bool CanExecute(object? sender, CommandContext e)
        {
            return BookSettings.Current.CanEdit;
        }

        public override void Execute(object? sender, CommandContext e)
        {
            BookSettings.Current.SetSortMode(PageSortMode.PixelCount);
        }
    }
}

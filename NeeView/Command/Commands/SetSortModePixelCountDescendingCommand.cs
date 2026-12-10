using NeeView.Properties;
using System.Windows.Data;


namespace NeeView
{
    public class SetSortModePixelCountDescendingCommand : CommandElement
    {
        public SetSortModePixelCountDescendingCommand()
        {
            this.Group = TextResources.GetString("CommandGroup.PageOrder");
            this.IsShowMessage = true;
        }

        public override BindingBase CreateIsCheckedBinding()
        {
            return BindingGenerator.SortMode(PageSortMode.PixelCountDescending);
        }

        public override bool CanExecute(object? sender, CommandContext e)
        {
            return BookSettings.Current.CanEdit;
        }

        public override void Execute(object? sender, CommandContext e)
        {
            BookSettings.Current.SetSortMode(PageSortMode.PixelCountDescending);
        }
    }
}

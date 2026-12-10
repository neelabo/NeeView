using NeeView.Properties;
using System.Windows.Data;


namespace NeeView
{
    public class SetSortModeAspectRatioCommand : CommandElement
    {
        public SetSortModeAspectRatioCommand()
        {
            this.Group = TextResources.GetString("CommandGroup.PageOrder");
            this.IsShowMessage = true;
        }

        public override BindingBase CreateIsCheckedBinding()
        {
            return BindingGenerator.SortMode(PageSortMode.AspectRatio);
        }

        public override bool CanExecute(object? sender, CommandContext e)
        {
            return BookSettings.Current.CanEdit;
        }

        public override void Execute(object? sender, CommandContext e)
        {
            BookSettings.Current.SetSortMode(PageSortMode.AspectRatio);
        }
    }
}

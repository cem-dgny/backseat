using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;

namespace Backseat.App.Controls.Guides;

public partial class GuideStagePreviewControl : UserControl
{
    public GuideStagePreviewControl()
    {
        InitializeComponent();
    }

    public bool HandleStageKey(Key key)
    {
        int count = StageList.Items.Count;
        if (count == 0)
        {
            return false;
        }

        int current = StageList.SelectedIndex;
        if (current < 0 && DataContext is ViewModels.GuidesViewModel viewModel && viewModel.SelectedStage is { } selected)
        {
            current = viewModel.Stages.IndexOf(selected);
        }

        int target = key switch
        {
            Key.Left => current <= 0 ? count - 1 : current - 1,
            Key.Right => current < 0 || current >= count - 1 ? 0 : current + 1,
            Key.Home => 0,
            Key.End => count - 1,
            _ => -1,
        };
        if (target < 0)
        {
            return false;
        }

        StageList.SelectedIndex = target;
        StageList.UpdateLayout();
        if (StageList.ItemContainerGenerator.ContainerFromIndex(target) is ListBoxItem item)
        {
            item.Focus();
            Keyboard.Focus(item);
        }

        return true;
    }

    private void OnStageKeyDown(object sender, KeyEventArgs e)
    {
        if (HandleStageKey(e.Key))
        {
            e.Handled = true;
        }
    }
}

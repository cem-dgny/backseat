using System.Windows.Controls;
using System.Windows.Input;
using Backseat.App.ViewModels;

namespace Backseat.App.Controls.Live;

public partial class TrustedResourceLinksPanelControl : UserControl
{
    public TrustedResourceLinksPanelControl()
    {
        InitializeComponent();
    }

    private void OnAddSiteKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Enter || e.Handled)
        {
            return;
        }

        if (DataContext is TrustedResourceLinksViewModel vm && vm.AddSiteCommand.CanExecute(null))
        {
            vm.AddSiteCommand.Execute(null);
            e.Handled = true;
        }
    }
}

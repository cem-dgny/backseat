using System.Windows;
using System.Windows.Controls;
using Backseat.App.ViewModels;
using Microsoft.Win32;

namespace Backseat.App.Controls.Settings;

public partial class ProfileManagerPanelControl : UserControl
{
    public ProfileManagerPanelControl()
    {
        InitializeComponent();
    }

    private void OnBrowsePackLogClick(object sender, RoutedEventArgs e)
    {
        if (DataContext is not ProfileManagerViewModel vm || !vm.ShowEditPackLogPath)
        {
            return;
        }

        var dialog = new OpenFileDialog
        {
            Title = "Select game log file",
            Filter = "Log files (*.log;*.txt;*.json;*.jsonl;*.csv)|*.log;*.txt;*.json;*.jsonl;*.csv|All files (*.*)|*.*",
            CheckFileExists = true,
        };
        if (dialog.ShowDialog() == true)
        {
            vm.EditPackManualLogPath = dialog.FileName;
        }
    }
}

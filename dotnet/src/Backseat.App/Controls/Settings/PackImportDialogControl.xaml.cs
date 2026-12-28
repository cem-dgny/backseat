using System.Windows;
using System.Windows.Controls;
using Backseat.App.ViewModels;
using Microsoft.Win32;

namespace Backseat.App.Controls.Settings;

/// <summary>
/// Pure WPF install preview and validation gate for importing declarative Game Packs.
/// </summary>
public partial class PackImportDialogControl : UserControl
{
    public PackImportDialogControl()
    {
        InitializeComponent();
    }

    private void OnChooseZipClick(object sender, RoutedEventArgs e)
    {
        if (DataContext is not PackImportViewModel vm || !vm.CanPickSource)
        {
            return;
        }

        if (vm.HasCustomZipPicker)
        {
            if (vm.PickZipCommand.CanExecute(null))
            {
                vm.PickZipCommand.Execute(null);
            }

            return;
        }

        var dialog = new OpenFileDialog
        {
            Title = "Select Game Pack ZIP archive",
            Filter = "Game Pack ZIP (*.zip)|*.zip|All files (*.*)|*.*",
            CheckFileExists = true,
        };
        if (dialog.ShowDialog() == true)
        {
            vm.LoadZipPreview(dialog.FileName);
        }
    }

    private void OnChooseFolderClick(object sender, RoutedEventArgs e)
    {
        if (DataContext is not PackImportViewModel vm || !vm.CanPickSource)
        {
            return;
        }

        if (vm.HasCustomFolderPicker)
        {
            if (vm.PickFolderCommand.CanExecute(null))
            {
                vm.PickFolderCommand.Execute(null);
            }

            return;
        }

        var dialog = new OpenFolderDialog
        {
            Title = "Select Game Pack folder",
            Multiselect = false,
        };
        if (dialog.ShowDialog() == true)
        {
            vm.LoadFolderPreview(dialog.FolderName);
        }
    }
}

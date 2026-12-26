using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using Backseat.App.ViewModels;
using Microsoft.Win32;

namespace Backseat.App.Controls.Onboarding;

/// <summary>
/// Step 2 (Game) onboarding control supporting Path of Exile 2 companion setup
/// (Client.txt detection, optional Mobalytics download, local build file upload,
/// collapsible help tip with Copy prompt, and Ctrl+C auto-stage), Another game
/// custom profile creation, and General Gaming.
/// </summary>
public partial class OnboardingGameStepControl : UserControl
{
    private readonly DispatcherTimer _copyResetTimer;
    private bool _isHintExpanded;

    public OnboardingGameStepControl()
    {
        InitializeComponent();
        _copyResetTimer = new DispatcherTimer
        {
            Interval = TimeSpan.FromSeconds(2.5),
        };
        _copyResetTimer.Tick += OnCopyResetTick;
        Unloaded += OnUnloaded;
    }

    /// <summary>Optional test seam overriding system clipboard writes.</summary>
    public Action<string>? CopyTextAction { get; set; }

    public bool IsBuildFileHintExpanded => _isHintExpanded;

    public void SetBuildFileHintExpanded(bool expanded)
    {
        _isHintExpanded = expanded;
        BuildFileHintCard.Visibility = expanded ? Visibility.Visible : Visibility.Collapsed;
        BuildFileHintChevron.Icon = expanded ? "IconChevronDown" : "IconChevronRight";
    }

    private void OnToggleBuildFileHintClick(object sender, RoutedEventArgs e)
    {
        SetBuildFileHintExpanded(!_isHintExpanded);
    }

    private void OnCopyBuildPromptClick(object sender, RoutedEventArgs e)
    {
        try
        {
            Action<string> copy = CopyTextAction ?? Clipboard.SetText;
            copy(GuidesViewModel.BuildGuidePromptText);
            CopyBuildPromptLabel.Text = "Copied";
            CopyBuildPromptIcon.Icon = "IconCheck";
            if (TryFindResource("StateReadyBrush") is System.Windows.Media.Brush readyBrush)
            {
                CopyBuildPromptIcon.Foreground = readyBrush;
            }

            _copyResetTimer.Stop();
            _copyResetTimer.Start();
        }
        catch (Exception ex) when (ex is ExternalException or InvalidOperationException)
        {
            Trace.TraceWarning($"Could not copy build prompt to clipboard: {ex.Message}");
        }
    }

    private void OnCopyResetTick(object? sender, EventArgs e)
    {
        _copyResetTimer.Stop();
        CopyBuildPromptLabel.Text = "Copy prompt";
        CopyBuildPromptIcon.Icon = "IconCopy";
        if (TryFindResource("TextSecondaryBrush") is System.Windows.Media.Brush secondaryBrush)
        {
            CopyBuildPromptIcon.Foreground = secondaryBrush;
        }
    }

    private void OnUnloaded(object sender, RoutedEventArgs e)
    {
        _copyResetTimer.Stop();
    }

    private void OnBrowseClientLogClick(object sender, RoutedEventArgs e)
    {
        if (DataContext is not OnboardingViewModel vm)
        {
            return;
        }

        var dialog = new OpenFileDialog
        {
            Title = "Select Path of Exile 2 Client.txt",
            Filter = "Client.txt|Client.txt|Text files (*.txt)|*.txt|All files (*.*)|*.*",
            CheckFileExists = true,
        };
        if (dialog.ShowDialog() == true)
        {
            vm.GameStep.SetClientLogPath(dialog.FileName);
        }
    }

    private async void OnUploadGuideFileClick(object sender, RoutedEventArgs e)
    {
        if (DataContext is not OnboardingViewModel vm)
        {
            return;
        }

        var dialog = new OpenFileDialog
        {
            Title = "Upload build guide file",
            Filter = "Guide files (*.md;*.txt;*.build;*.json)|*.md;*.txt;*.build;*.json|All files (*.*)|*.*",
            CheckFileExists = true,
        };
        if (dialog.ShowDialog() == true)
        {
            await vm.GameStep.ImportGuideFileAsync(dialog.FileName).ConfigureAwait(true);
        }
    }
}

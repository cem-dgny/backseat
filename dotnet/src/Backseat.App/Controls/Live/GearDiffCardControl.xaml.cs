using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using Backseat.App.ViewModels;

namespace Backseat.App.Controls.Live;

public partial class GearDiffCardControl : UserControl
{
    private const double CompactWidthThreshold = 700;

    public static readonly DependencyProperty IsCompactProperty = DependencyProperty.Register(
        nameof(IsCompact),
        typeof(bool),
        typeof(GearDiffCardControl),
        new PropertyMetadata(false, OnIsCompactChanged));

    private bool _hasExplicitCompact;
    private bool _isApplyingAutoCompact;

    public GearDiffCardControl()
    {
        InitializeComponent();
        SizeChanged += OnSizeChanged;
        DataContextChanged += OnDataContextChanged;
    }

    public bool IsCompact
    {
        get => (bool)GetValue(IsCompactProperty);
        set => SetValue(IsCompactProperty, value);
    }

    private static void OnIsCompactChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        var control = (GearDiffCardControl)d;
        if (!control._isApplyingAutoCompact)
        {
            control._hasExplicitCompact = true;
        }

        control.SyncCompactToViewModel();
    }

    private void OnSizeChanged(object sender, SizeChangedEventArgs e)
    {
        if (_hasExplicitCompact || BindingOperations.IsDataBound(this, IsCompactProperty))
        {
            return;
        }

        bool compact = ActualWidth > 0 && ActualWidth < CompactWidthThreshold;
        if (compact == IsCompact)
        {
            return;
        }

        _isApplyingAutoCompact = true;
        try
        {
            SetCurrentValue(IsCompactProperty, compact);
        }
        finally
        {
            _isApplyingAutoCompact = false;
        }
    }

    private void OnDataContextChanged(object sender, DependencyPropertyChangedEventArgs e)
    {
        SyncCompactToViewModel();
    }

    private void SyncCompactToViewModel()
    {
        if (DataContext is GearDiffViewModel vm && vm.IsCompact != IsCompact)
        {
            vm.IsCompact = IsCompact;
        }
    }
}

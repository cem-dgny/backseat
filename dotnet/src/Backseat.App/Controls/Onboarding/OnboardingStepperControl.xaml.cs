using System.Windows;
using System.Windows.Controls;

namespace Backseat.App.Controls.Onboarding;

/// <summary>
/// Compact 5-step horizontal wizard stepper (AI, Game, Voice, Controls, Personalize)
/// hosted inside the 52px onboarding header bar.
/// </summary>
public partial class OnboardingStepperControl : UserControl
{
    public static readonly DependencyProperty IsCompactProperty = DependencyProperty.Register(
        nameof(IsCompact),
        typeof(bool),
        typeof(OnboardingStepperControl),
        new PropertyMetadata(false));

    public OnboardingStepperControl()
    {
        InitializeComponent();
    }

    public bool IsCompact
    {
        get => (bool)GetValue(IsCompactProperty);
        set => SetValue(IsCompactProperty, value);
    }
}

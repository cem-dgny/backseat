using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using Backseat.Core.Contracts;

namespace Backseat.App.Controls.Live;

public partial class StatusDockControl : UserControl
{
    public static readonly DependencyProperty StateProperty = DependencyProperty.Register(
        nameof(State),
        typeof(UiState),
        typeof(StatusDockControl),
        new PropertyMetadata(UiState.Ready, OnStateChanged));

    public static readonly DependencyProperty LabelProperty = DependencyProperty.Register(
        nameof(Label),
        typeof(string),
        typeof(StatusDockControl),
        new PropertyMetadata(string.Empty, OnLabelChanged));

    public static readonly DependencyProperty EffectiveLabelProperty = DependencyProperty.Register(
        nameof(EffectiveLabel),
        typeof(string),
        typeof(StatusDockControl),
        new PropertyMetadata("Ready"));

    public static readonly DependencyProperty DotStateProperty = DependencyProperty.Register(
        nameof(DotState),
        typeof(UiState),
        typeof(StatusDockControl),
        new PropertyMetadata(UiState.Ready));

    public static readonly DependencyProperty DetailProperty = DependencyProperty.Register(
        nameof(Detail),
        typeof(string),
        typeof(StatusDockControl),
        new PropertyMetadata(string.Empty));

    public static readonly DependencyProperty MicLevelProperty = DependencyProperty.Register(
        nameof(MicLevel),
        typeof(double),
        typeof(StatusDockControl),
        new FrameworkPropertyMetadata(0d, null, CoerceMicLevel));

    public static readonly DependencyProperty StopSpeakingCommandProperty = DependencyProperty.Register(
        nameof(StopSpeakingCommand),
        typeof(ICommand),
        typeof(StatusDockControl),
        new PropertyMetadata(null));

    public static readonly DependencyProperty ResetSessionCommandProperty = DependencyProperty.Register(
        nameof(ResetSessionCommand),
        typeof(ICommand),
        typeof(StatusDockControl),
        new PropertyMetadata(null));

    public static readonly DependencyProperty StopSpeakingTooltipProperty = DependencyProperty.Register(
        nameof(StopSpeakingTooltip),
        typeof(string),
        typeof(StatusDockControl),
        new PropertyMetadata("Stop speaking"));

    public static readonly DependencyProperty NewChatTooltipProperty = DependencyProperty.Register(
        nameof(NewChatTooltip),
        typeof(string),
        typeof(StatusDockControl),
        new PropertyMetadata("New chat"));

    public static readonly DependencyProperty IsStopSpeakingEnabledProperty = DependencyProperty.Register(
        nameof(IsStopSpeakingEnabled),
        typeof(bool),
        typeof(StatusDockControl),
        new PropertyMetadata(false));

    public static readonly DependencyProperty IsTtsMutedProperty = DependencyProperty.Register(
        nameof(IsTtsMuted),
        typeof(bool),
        typeof(StatusDockControl),
        new PropertyMetadata(false, OnIsTtsMutedChanged));

    public static readonly DependencyProperty ToggleMuteCommandProperty = DependencyProperty.Register(
        nameof(ToggleMuteCommand),
        typeof(ICommand),
        typeof(StatusDockControl),
        new PropertyMetadata(null));

    public static readonly DependencyProperty MuteIconProperty = DependencyProperty.Register(
        nameof(MuteIcon),
        typeof(string),
        typeof(StatusDockControl),
        new PropertyMetadata("IconSpeaker"));

    public static readonly DependencyProperty MuteTooltipProperty = DependencyProperty.Register(
        nameof(MuteTooltip),
        typeof(string),
        typeof(StatusDockControl),
        new PropertyMetadata("Mute voice"));

    public static readonly DependencyProperty IsOpenMicModeProperty = DependencyProperty.Register(
        nameof(IsOpenMicMode),
        typeof(bool),
        typeof(StatusDockControl),
        new PropertyMetadata(false, OnOpenMicStateChanged));

    public static readonly DependencyProperty IsMicMutedProperty = DependencyProperty.Register(
        nameof(IsMicMuted),
        typeof(bool),
        typeof(StatusDockControl),
        new PropertyMetadata(false, OnOpenMicStateChanged));

    public static readonly DependencyProperty ToggleMicMuteCommandProperty = DependencyProperty.Register(
        nameof(ToggleMicMuteCommand),
        typeof(ICommand),
        typeof(StatusDockControl),
        new PropertyMetadata(null));

    public static readonly DependencyProperty MicPauseIconProperty = DependencyProperty.Register(
        nameof(MicPauseIcon),
        typeof(string),
        typeof(StatusDockControl),
        new PropertyMetadata("IconMic"));

    public static readonly DependencyProperty MicPauseTooltipProperty = DependencyProperty.Register(
        nameof(MicPauseTooltip),
        typeof(string),
        typeof(StatusDockControl),
        new PropertyMetadata("Pause open mic"));

    public static readonly DependencyProperty MicPauseVisibilityProperty = DependencyProperty.Register(
        nameof(MicPauseVisibility),
        typeof(Visibility),
        typeof(StatusDockControl),
        new PropertyMetadata(Visibility.Collapsed));

    public static readonly DependencyProperty ToggleHotMicCommandProperty = DependencyProperty.Register(
        nameof(ToggleHotMicCommand),
        typeof(ICommand),
        typeof(StatusDockControl),
        new PropertyMetadata(null));

    public static readonly DependencyProperty HotMicPillTextProperty = DependencyProperty.Register(
        nameof(HotMicPillText),
        typeof(string),
        typeof(StatusDockControl),
        new PropertyMetadata("Hot Mic Off"));

    public static readonly DependencyProperty HotMicTooltipProperty = DependencyProperty.Register(
        nameof(HotMicTooltip),
        typeof(string),
        typeof(StatusDockControl),
        new PropertyMetadata("Turn Hot Mic on (hands-free open mic)"));

    public static readonly DependencyProperty HotMicIconProperty = DependencyProperty.Register(
        nameof(HotMicIcon),
        typeof(string),
        typeof(StatusDockControl),
        new PropertyMetadata("IconMicOff"));

    public static readonly DependencyProperty HotMicTagProperty = DependencyProperty.Register(
        nameof(HotMicTag),
        typeof(string),
        typeof(StatusDockControl),
        new PropertyMetadata("Off"));

    private bool _updatingDerived;

    public StatusDockControl()
    {
        InitializeComponent();
        UpdateDerived();
    }

    public UiState State
    {
        get => (UiState)GetValue(StateProperty);
        set => SetValue(StateProperty, value);
    }

    public string Label
    {
        get => (string)GetValue(LabelProperty);
        set => SetValue(LabelProperty, value);
    }

    public string EffectiveLabel
    {
        get => (string)GetValue(EffectiveLabelProperty);
        private set => SetValue(EffectiveLabelProperty, value);
    }

    public UiState DotState
    {
        get => (UiState)GetValue(DotStateProperty);
        private set => SetValue(DotStateProperty, value);
    }

    public string Detail
    {
        get => (string)GetValue(DetailProperty);
        set => SetValue(DetailProperty, value);
    }

    public double MicLevel
    {
        get => (double)GetValue(MicLevelProperty);
        set => SetValue(MicLevelProperty, value);
    }

    public ICommand? StopSpeakingCommand
    {
        get => (ICommand?)GetValue(StopSpeakingCommandProperty);
        set => SetValue(StopSpeakingCommandProperty, value);
    }

    public ICommand? ResetSessionCommand
    {
        get => (ICommand?)GetValue(ResetSessionCommandProperty);
        set => SetValue(ResetSessionCommandProperty, value);
    }

    public string StopSpeakingTooltip
    {
        get => (string)GetValue(StopSpeakingTooltipProperty);
        set => SetValue(StopSpeakingTooltipProperty, value);
    }

    public string NewChatTooltip
    {
        get => (string)GetValue(NewChatTooltipProperty);
        set => SetValue(NewChatTooltipProperty, value);
    }

    public bool IsStopSpeakingEnabled
    {
        get => (bool)GetValue(IsStopSpeakingEnabledProperty);
        private set => SetValue(IsStopSpeakingEnabledProperty, value);
    }

    public bool IsTtsMuted
    {
        get => (bool)GetValue(IsTtsMutedProperty);
        set => SetValue(IsTtsMutedProperty, value);
    }

    public ICommand? ToggleMuteCommand
    {
        get => (ICommand?)GetValue(ToggleMuteCommandProperty);
        set => SetValue(ToggleMuteCommandProperty, value);
    }

    public string MuteIcon
    {
        get => (string)GetValue(MuteIconProperty);
        private set => SetValue(MuteIconProperty, value);
    }

    public string MuteTooltip
    {
        get => (string)GetValue(MuteTooltipProperty);
        private set => SetValue(MuteTooltipProperty, value);
    }

    public bool IsOpenMicMode
    {
        get => (bool)GetValue(IsOpenMicModeProperty);
        set => SetValue(IsOpenMicModeProperty, value);
    }

    public bool IsMicMuted
    {
        get => (bool)GetValue(IsMicMutedProperty);
        set => SetValue(IsMicMutedProperty, value);
    }

    public ICommand? ToggleMicMuteCommand
    {
        get => (ICommand?)GetValue(ToggleMicMuteCommandProperty);
        set => SetValue(ToggleMicMuteCommandProperty, value);
    }

    public string MicPauseIcon
    {
        get => (string)GetValue(MicPauseIconProperty);
        private set => SetValue(MicPauseIconProperty, value);
    }

    public string MicPauseTooltip
    {
        get => (string)GetValue(MicPauseTooltipProperty);
        private set => SetValue(MicPauseTooltipProperty, value);
    }

    public Visibility MicPauseVisibility
    {
        get => (Visibility)GetValue(MicPauseVisibilityProperty);
        private set => SetValue(MicPauseVisibilityProperty, value);
    }

    public ICommand? ToggleHotMicCommand
    {
        get => (ICommand?)GetValue(ToggleHotMicCommandProperty);
        set => SetValue(ToggleHotMicCommandProperty, value);
    }

    public string HotMicPillText
    {
        get => (string)GetValue(HotMicPillTextProperty);
        private set => SetValue(HotMicPillTextProperty, value);
    }

    public string HotMicTooltip
    {
        get => (string)GetValue(HotMicTooltipProperty);
        private set => SetValue(HotMicTooltipProperty, value);
    }

    public string HotMicIcon
    {
        get => (string)GetValue(HotMicIconProperty);
        private set => SetValue(HotMicIconProperty, value);
    }

    public string HotMicTag
    {
        get => (string)GetValue(HotMicTagProperty);
        private set => SetValue(HotMicTagProperty, value);
    }

    private static void OnStateChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        ((StatusDockControl)d).UpdateDerived();
    }

    private static void OnLabelChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        ((StatusDockControl)d).UpdateDerived();
    }

    private static void OnIsTtsMutedChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        ((StatusDockControl)d).UpdateDerived();
    }

    private static void OnOpenMicStateChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        ((StatusDockControl)d).UpdateDerived();
    }

    private static object CoerceMicLevel(DependencyObject d, object baseValue)
    {
        if (baseValue is not double value || !double.IsFinite(value))
        {
            return 0d;
        }

        return Math.Clamp(value, 0d, 1d);
    }

    private void UpdateDerived()
    {
        if (_updatingDerived)
        {
            return;
        }

        _updatingDerived = true;
        try
        {
            string defaultLabel = State switch
            {
                UiState.Ready => "Ready",
                UiState.Listening => "Listening",
                UiState.Thinking => "Thinking",
                UiState.Speaking => "Speaking",
                UiState.Starting => "Starting",
                UiState.Error => "Error",
                _ => string.Empty,
            };

            EffectiveLabel = string.IsNullOrWhiteSpace(Label) ? defaultLabel : Label;
            DotState = IsOpenMicMode && IsMicMuted ? UiState.Thinking : State;
            IsStopSpeakingEnabled = State == UiState.Speaking || State == UiState.Thinking;
            MuteIcon = IsTtsMuted ? "IconSpeakerMuted" : "IconSpeaker";
            MuteTooltip = IsTtsMuted ? "Unmute voice" : "Mute voice";
            MicPauseVisibility = IsOpenMicMode ? Visibility.Visible : Visibility.Collapsed;
            MicPauseIcon = IsMicMuted ? "IconMicOff" : "IconMic";
            MicPauseTooltip = IsMicMuted ? "Resume open mic" : "Pause open mic";
            HotMicTag = IsOpenMicMode ? "On" : "Off";
            HotMicPillText = IsOpenMicMode ? "Hot Mic On" : "Hot Mic Off";
            HotMicTooltip = IsOpenMicMode
                ? "Hot Mic is on. Click to turn off."
                : "Turn Hot Mic on (hands-free open mic)";
            HotMicIcon = IsOpenMicMode ? "IconMic" : "IconMicOff";
        }
        finally
        {
            _updatingDerived = false;
        }
    }
}

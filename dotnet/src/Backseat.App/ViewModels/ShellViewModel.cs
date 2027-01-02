using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Windows;
using System.Windows.Input;
using Backseat.App.Infrastructure;
using Backseat.App.Services;
using Backseat.Core.Contracts;

namespace Backseat.App.ViewModels;

public sealed class ProfileMenuItemViewModel
{
    public ProfileMenuItemViewModel(
        ShellViewModel owner,
        ProfileSummary profile,
        bool isActive)
    {
        ArgumentNullException.ThrowIfNull(owner);
        ArgumentNullException.ThrowIfNull(profile);
        Key = profile.Key;
        DisplayName = string.IsNullOrWhiteSpace(profile.DisplayName) ? profile.Key : profile.DisplayName;
        IsActive = isActive;
        SelectCommand = new RelayCommand(() => owner.ActivateProfileCommand.Execute(Key));
    }

    public string Key { get; }

    public string DisplayName { get; }

    public bool IsActive { get; }

    public ICommand SelectCommand { get; }
}

/// <summary>
/// Responsive shell state: active view navigation, deep-linked tab/slot
/// requests, profile menu state, width-driven layout thresholds, and the
/// window-level Escape priority chain.
/// </summary>
public sealed class ShellViewModel : ObservableObject, IDisposable
{
    private const double WideSidebarWidth = 224;
    private const double MediumSidebarWidth = 200;
    private const double NarrowSidebarWidth = 64;
    private const double CompactSidebarWidth = 56;

    private readonly IUiDispatcher _dispatcher;
    private readonly ToastService _toasts;
    private readonly IOrchestrator _orchestrator;
    private readonly Action<string>? _onDismissPlayerProfilePrompt;
    private readonly IConfigService _config;
    private readonly IProfileDocumentService _profileDocuments;
    private readonly LiveViewModel _live;
    private readonly CharacterViewModel _character;
    private readonly GuidesViewModel _guides;
    private readonly SettingsViewModel _settings;
    private readonly IUiEventSource? _events;
    private readonly HotMicToggle _hotMicToggle;
    private IDisposable? _subscription;
    private OnboardingViewModel? _onboarding;
    private bool _isOnboardingOpen;

    private UiSnapshot _snapshot = new();
    private AppView _activeView = AppView.Live;
    private AdaptiveState _adaptive = AdaptiveState.Wide;
    private bool _isProfileMenuOpen;
    private string _activeProfileKey = "poe2";
    private string _activeProfileDisplayName = "Path of Exile 2";
    private string _activeProfileSubLabel = "Companion profile";
    private string _switchProfileKey = "CTRL+SHIFT+P";
    private string? _selectedGearSlot;
    private string? _characterRequestedTab;
    private string? _pendingCharacterTab;
    private string? _pendingGearSlot;
    private IReadOnlyList<ProfileSummary> _profiles = [];
    private bool _disposed;
    private int _micDispatchScheduled;
    private double _pendingMicLevel;
    private double _pendingMicElapsed;

    public ShellViewModel(
        IUiDispatcher dispatcher,
        ToastService toasts,
        IOrchestrator orchestrator,
        IConfigService config,
        IProfileDocumentService profiles,
        IGuideService guides,
        IAudioDeviceService audioDevices,
        IClipboard clipboard,
        IMemoryService? memory,
        LiveViewModel live,
        CharacterViewModel character,
        GuidesViewModel guidesVm,
        SettingsViewModel settings)
        : this(
            dispatcher,
            toasts,
            orchestrator,
            config,
            profiles,
            guides,
            audioDevices,
            clipboard,
            memory,
            live,
            character,
            guidesVm,
            settings,
            events: null)
    {
    }

    public ShellViewModel(
        IUiDispatcher dispatcher,
        ToastService toasts,
        IOrchestrator orchestrator,
        IConfigService config,
        IProfileDocumentService profiles,
        IGuideService guides,
        IAudioDeviceService audioDevices,
        IClipboard clipboard,
        IMemoryService? memory,
        LiveViewModel live,
        CharacterViewModel character,
        GuidesViewModel guidesVm,
        SettingsViewModel settings,
        IUiEventSource? events,
        Action<string>? onDismissPlayerProfilePrompt = null,
        IProfileManager? profileManager = null,
        Func<string, CancellationToken, Task<ProfileRecord>>? createQuickGame = null,
        OnboardingViewModel? onboarding = null,
        HotMicToggle? hotMicToggle = null)
    {
        ArgumentNullException.ThrowIfNull(dispatcher);
        ArgumentNullException.ThrowIfNull(toasts);
        ArgumentNullException.ThrowIfNull(orchestrator);
        ArgumentNullException.ThrowIfNull(config);
        ArgumentNullException.ThrowIfNull(profiles);
        ArgumentNullException.ThrowIfNull(guides);
        ArgumentNullException.ThrowIfNull(audioDevices);
        ArgumentNullException.ThrowIfNull(clipboard);
        _ = memory;
        ArgumentNullException.ThrowIfNull(live);
        ArgumentNullException.ThrowIfNull(character);
        ArgumentNullException.ThrowIfNull(guidesVm);
        ArgumentNullException.ThrowIfNull(settings);

        _dispatcher = dispatcher;
        _toasts = toasts;
        _orchestrator = orchestrator;
        _onDismissPlayerProfilePrompt = onDismissPlayerProfilePrompt;
        _config = config;
        _profileDocuments = profiles;
        _live = live;
        _character = character;
        _guides = guidesVm;
        _settings = settings;
        _events = events;
        _hotMicToggle = hotMicToggle ?? new HotMicToggle(config);

        Func<string, CancellationToken, Task<ProfileRecord>>? resolvedQuickAdd = createQuickGame
            ?? (profileManager is null
                ? null
                : (name, ct) => profileManager.CreateQuickGameProfileAsync(name, activate: true, ct));
        QuickAddGame = new QuickAddGameViewModel(
            dispatcher,
            toasts,
            resolvedQuickAdd,
            onAdded: OnQuickGameAdded);

        NavigateCommand = new RelayCommand<object>(parameter => NavigateParameter(parameter));
        ActivateProfileCommand = new RelayCommand<string>(
            key =>
            {
                if (!string.IsNullOrWhiteSpace(key))
                {
                    _ = ActivateProfileAsync(key);
                }
            },
            key => !string.IsNullOrWhiteSpace(key));
        ToggleCompanionCommand = new RelayCommand(() => CompanionOpen = !CompanionOpen);
        ToggleHotMicCommand = new AsyncRelayCommand(() => ToggleHotMicAsync());
        OpenProfileMenuCommand = new RelayCommand(() => IsProfileMenuOpen = true);
        CloseProfileMenuCommand = new RelayCommand(() => IsProfileMenuOpen = false);
        ToggleProfileMenuCommand = new RelayCommand(() => IsProfileMenuOpen = !IsProfileMenuOpen);
        OpenProfilesSettingsCommand = new RelayCommand(OpenProfilesSettings);
        CloseOverlaysCommand = new RelayCommand(() => HandleEscape());

        _character.NavigateLiveRequested += OnCharacterNavigateLiveRequested;
        _character.GearSlotSelected += OnCharacterGearSlotSelected;
        _character.InterviewRequested += OnCharacterInterviewRequested;
        _settings.Profiles.PersonalizeNewProfileRequested += OnProfilePersonalizeRequested;
        _settings.Profiles.DismissNewProfilePersonalizationRequested += OnProfileDismissRequested;
        _settings.Updates.PropertyChanged += OnUpdatePropertyChanged;
        _live.PropertyChanged += OnLivePropertyChanged;

        _live.SetAdaptiveState(_adaptive);
        _live.ProfileSelector.SwitchProfileRequested += OnSwitchProfileRequested;
        _live.ProfileSelector.SetRailCompact(!ShowSidebarLabels);

        UiSnapshot initial = events?.Snapshot ?? new UiSnapshot();
        _snapshot = initial;
        ApplySnapshot(initial);

        if (events is not null)
        {
            _subscription = events.Subscribe(OnUiEvent);
        }

        if (onboarding is not null)
        {
            AttachOnboarding(onboarding);
        }
    }

    public LiveViewModel Live => _live;

    public ICommand ToggleHotMicCommand { get; }

    public bool IsHotMicOn =>
        string.Equals(_snapshot.Ui?.RecordingMode, HotMicToggle.OpenMicMode, StringComparison.OrdinalIgnoreCase);

    public CompanionProfileSelectorViewModel ProfileSelector => _live.ProfileSelector;

    public CharacterViewModel Character => _character;

    public GuidesViewModel Guides => _guides;

    public SettingsViewModel Settings => _settings;

    public OnboardingViewModel? Onboarding => _onboarding;

    public bool IsOnboardingOpen
    {
        get => _isOnboardingOpen;
        private set => SetProperty(ref _isOnboardingOpen, value);
    }

    public QuickAddGameViewModel QuickAddGame { get; }

    public ToastService Toast => _toasts;

    internal ToastService Toasts => _toasts;

    public ObservableCollection<ToastItem> ToastItems => _toasts.Toasts;

    public UiSnapshot Snapshot => _snapshot;

    public AppView ActiveView => _activeView;

    public AdaptiveState Adaptive => _adaptive;

    public AdaptiveState AdaptiveState => _adaptive;

    public double SidebarWidth => _adaptive switch
    {
        AdaptiveState.Wide => WideSidebarWidth,
        AdaptiveState.Medium => MediumSidebarWidth,
        AdaptiveState.Narrow => NarrowSidebarWidth,
        _ => CompactSidebarWidth,
    };

    public GridLength SidebarWidthGridLength => new(SidebarWidth);

    public bool ShowSidebarLabels => _adaptive is AdaptiveState.Wide or AdaptiveState.Medium;

    public bool ShowShortcutHints => false;

    public bool IsDockInBottomBar => _adaptive is AdaptiveState.Narrow or AdaptiveState.Compact;

    public bool IsDockInSidebar => !IsDockInBottomBar;

    public bool IsWide => _adaptive == AdaptiveState.Wide;

    public bool IsMedium => _adaptive == AdaptiveState.Medium;

    public bool IsNarrow => _adaptive == AdaptiveState.Narrow;

    public bool IsCompact => _adaptive == AdaptiveState.Compact;

    public HorizontalAlignment SidebarContentAlignment =>
        ShowSidebarLabels ? HorizontalAlignment.Left : HorizontalAlignment.Center;

    public Thickness SidebarNavPadding =>
        ShowSidebarLabels ? new Thickness(12, 8, 12, 8) : new Thickness(0, 8, 0, 8);

    public bool IsProfileMenuOpen
    {
        get => _isProfileMenuOpen;
        set
        {
            if (!SetProperty(ref _isProfileMenuOpen, value))
            {
                return;
            }

            _live.ProfileSelector.SetProfileMenuOpen(value);
            if (!value)
            {
                QuickAddGame.Clear();
            }
        }
    }

    public bool ShowCharacterNav
    {
        get
        {
            string? schemaKey = _snapshot.Memory?.SchemaKey;
            if (!string.IsNullOrWhiteSpace(schemaKey))
            {
                return !string.Equals(schemaKey, "generic", StringComparison.OrdinalIgnoreCase);
            }

            ProfileRowViewModel? activeRecord = _settings.Profiles.Profiles.FirstOrDefault(
                item => string.Equals(item.Key, ActiveProfileKey, StringComparison.Ordinal));
            if (activeRecord is not null && !string.IsNullOrWhiteSpace(activeRecord.SchemaLabel))
            {
                return !string.Equals(activeRecord.SchemaLabel, "generic", StringComparison.OrdinalIgnoreCase);
            }

            return string.Equals(ActiveProfileKey, "poe2", StringComparison.OrdinalIgnoreCase);
        }
    }

    public bool CompanionOpen
    {
        get => _live.IsCompanionOpen;
        set
        {
            if (_live.IsCompanionOpen == value)
            {
                return;
            }

            _live.IsCompanionOpen = value;
            OnPropertyChanged();
        }
    }

    public string? SelectedGearSlot
    {
        get => _selectedGearSlot;
        set => SetProperty(ref _selectedGearSlot, value);
    }

    public string? CharacterRequestedTab
    {
        get => _characterRequestedTab;
        private set => SetProperty(ref _characterRequestedTab, value);
    }

    public string ActiveProfileKey
    {
        get => _activeProfileKey;
        private set => SetProperty(ref _activeProfileKey, value);
    }

    public string ActiveProfileDisplayName
    {
        get => _activeProfileDisplayName;
        private set => SetProperty(ref _activeProfileDisplayName, value);
    }

    public string ActiveProfileSubLabel
    {
        get => _activeProfileSubLabel;
        private set => SetProperty(ref _activeProfileSubLabel, value);
    }

    public string SwitchProfileKey
    {
        get => _switchProfileKey;
        private set => SetProperty(ref _switchProfileKey, value);
    }

    public IReadOnlyList<ProfileSummary> Profiles
    {
        get => _profiles;
        private set => SetProperty(ref _profiles, value);
    }

    public ObservableCollection<ProfileMenuItemViewModel> ProfileMenuItems { get; } = [];

    public bool IsLiveView => _activeView == AppView.Live;

    public bool IsCharacterView => _activeView == AppView.Character;

    public bool IsSettingsView => _activeView == AppView.Settings;

    public string LiveNavTag => _activeView == AppView.Live ? "Active" : string.Empty;

    public string SettingsNavTag => _activeView == AppView.Settings ? "Active" : string.Empty;

    public bool HasAvailableUpdate => _settings.Updates.IsUpdateAvailable;

    public string SettingsNavToolTip => HasAvailableUpdate ? "Settings (Update available)" : "Settings";

    public bool MinimizeToTray => _snapshot.Ui?.MinimizeToTray == true;

    public bool CloseToTray => _snapshot.Ui?.CloseToTray == true;

    public bool TrayEnabled => MinimizeToTray || CloseToTray;

    public bool CanStopSpeaking => _snapshot.State == UiState.Speaking;

    public bool IsTtsMuted => _snapshot.Ui?.TtsMuted == true;

    public string TrayToolTip => TrayText.FormatTooltip(_snapshot.State, ActiveProfileDisplayName);

    public ICommand NavigateCommand { get; }

    public RelayCommand<string> ActivateProfileCommand { get; }

    public RelayCommand ToggleCompanionCommand { get; }

    public RelayCommand OpenProfileMenuCommand { get; }

    public RelayCommand CloseProfileMenuCommand { get; }

    public RelayCommand ToggleProfileMenuCommand { get; }

    public RelayCommand OpenProfilesSettingsCommand { get; }

    public RelayCommand CloseOverlaysCommand { get; }

    public Task InitializeAsync()
    {
        ApplySnapshot(_events?.Snapshot ?? _snapshot);
        return Task.CompletedTask;
    }

    public void UpdateWidth(double width)
    {
        if (!double.IsFinite(width) || width <= 0)
        {
            return;
        }

        AdaptiveState next = AdaptiveStateHelper.FromWidth(width);
        if (_adaptive == next)
        {
            _live.SetAdaptiveState(next, width);
            return;
        }

        _adaptive = next;
        _live.SetAdaptiveState(next, width);
        NotifyLayoutChanged();
    }

    public void Navigate(AppView view)
    {
        if (view == AppView.Guides)
        {
            ShowGuides();
            return;
        }

        if (_activeView == AppView.Settings && view != AppView.Settings)
        {
            _ = _settings.DeactivateAsync();
        }

        if (_activeView != view)
        {
            _activeView = view;
            OnPropertyChanged(nameof(ActiveView));
            NotifyActiveViewChanged();
        }

        IsProfileMenuOpen = false;
        EnsureViewInitialized(view);
    }

    public void NavigateTo(object? parameter) => NavigateParameter(parameter);

    public void ShowCharacterNotes()
    {
        _pendingGearSlot = null;
        _pendingCharacterTab = null;
        CharacterRequestedTab = null;
        Navigate(AppView.Live);
        _live.IsCompanionOpen = true;
        _live.Companion.NavigateTo(CompanionSubView.Handoff);
    }

    public void ShowCharacterGearSlot(string? slot)
    {
        if (!string.IsNullOrWhiteSpace(slot))
        {
            SelectedGearSlot = slot;
            _pendingGearSlot = slot;
        }

        CharacterRequestedTab = "gear";
        _pendingCharacterTab = "gear";
        Navigate(AppView.Character);
        ApplyPendingCharacterRequests();
    }

    public void ShowMyBuild() => ShowCharacterTab("mybuild");

    public void ShowCharacterTab(string? tab)
    {
        string normalized = (tab ?? string.Empty).Trim().ToLowerInvariant() switch
        {
            "gear" => "gear",
            "loadout" => "loadout",
            "guides" or "build guide" or "buildguide" => "guides",
            _ => "mybuild",
        };
        if (normalized == "guides")
        {
            ShowGuides();
            return;
        }

        _pendingGearSlot = null;
        CharacterRequestedTab = normalized;
        _pendingCharacterTab = normalized;
        Navigate(AppView.Character);
        ApplyPendingCharacterRequests();
    }

    public void ShowGuides()
    {
        _pendingGearSlot = null;
        _pendingCharacterTab = null;
        CharacterRequestedTab = null;
        Navigate(AppView.Live);
        _live.IsCompanionOpen = true;
        _live.ProfileSelector.Reveal();
        _ = RunSafeAsync(() => _guides.EnsureLoadedAsync(), "build guide");
    }

    public void ShowLive()
    {
        Navigate(AppView.Live);
    }

    private void OpenProfilesSettings()
    {
        IsProfileMenuOpen = false;
        Navigate(AppView.Settings);
        _settings.RequestProfilesSection();
    }

    public async Task ActivateProfileAsync(string profileKey)
    {
        if (string.IsNullOrWhiteSpace(profileKey))
        {
            return;
        }

        IsProfileMenuOpen = false;
        if (string.Equals(profileKey, ActiveProfileKey, StringComparison.Ordinal))
        {
            return;
        }

        try
        {
            await _profileDocuments.ActivateProfileAsync(profileKey).ConfigureAwait(true);
        }
        catch (Exception ex)
        {
            _toasts.ShowError($"Could not switch profile: {RelativeTimeFormatter.ErrorText(ex)}");
        }
    }

    public void ApplySnapshot(UiSnapshot snapshot)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        if (!_dispatcher.CheckAccess())
        {
            _dispatcher.BeginInvoke(() => ApplySnapshot(snapshot));
            return;
        }

        if (_disposed)
        {
            return;
        }

        _snapshot = snapshot;
        OnPropertyChanged(nameof(Snapshot));

        _live.ApplySnapshot(snapshot);
        _live.SetAdaptiveState(_adaptive);
        _character.Update(snapshot);
        _settings.Update(snapshot);

        string key = string.IsNullOrWhiteSpace(snapshot.ActiveProfile)
            ? _config.Config.ActiveProfileKey
            : snapshot.ActiveProfile;
        IReadOnlyList<ProfileSummary> profiles = snapshot.Profiles ?? [];
        ProfileSummary? active = profiles.FirstOrDefault(item =>
            string.Equals(item.Key, key, StringComparison.Ordinal));
        string displayName = !string.IsNullOrWhiteSpace(active?.DisplayName)
            ? active.DisplayName
            : !string.IsNullOrWhiteSpace(key)
                ? key
                : "Profile";
        string memorySummary = snapshot.Memory?.Character?.Summary ?? string.Empty;
        string subLabel = !string.IsNullOrWhiteSpace(memorySummary)
            ? memorySummary
            : string.Equals(key, "general", StringComparison.Ordinal)
                ? "Any game"
                : "Companion profile";

        ActiveProfileKey = key;
        ActiveProfileDisplayName = displayName;
        ActiveProfileSubLabel = subLabel;
        Profiles = profiles;
        SwitchProfileKey = string.IsNullOrWhiteSpace(snapshot.Hotkeys?.SwitchProfile)
            ? "CTRL+SHIFT+P"
            : snapshot.Hotkeys.SwitchProfile;

        RefreshProfileMenuItems(profiles, key);
        SyncProfileManagerWithSnapshot(profiles, key);
        _guides.SetActiveProfile(key, displayName);
        _ = _guides.EnsureLoadedAsync();
        ApplyPendingCharacterRequests();
        OnPropertyChanged(nameof(ShowCharacterNav));
        if (!ShowCharacterNav && _activeView == AppView.Character)
        {
            Navigate(AppView.Live);
        }

        OnPropertyChanged(nameof(MinimizeToTray));
        OnPropertyChanged(nameof(CloseToTray));
        OnPropertyChanged(nameof(TrayEnabled));
        OnPropertyChanged(nameof(CanStopSpeaking));
        OnPropertyChanged(nameof(IsTtsMuted));
        OnPropertyChanged(nameof(IsHotMicOn));
        OnPropertyChanged(nameof(TrayToolTip));
    }

    public async Task ToggleHotMicAsync(CancellationToken ct = default)
    {
        try
        {
            HotMicToggleResult result = await _hotMicToggle.ToggleAsync(ct).ConfigureAwait(true);
            await _dispatcher.InvokeAsync(() => ApplyHotMicMode(result.RecordingMode));
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            _toasts.ShowError("Could not toggle Hot Mic");
        }
    }

    private void ApplyHotMicMode(string mode)
    {
        string normalized = (mode ?? string.Empty).Trim().ToLowerInvariant();
        if (normalized is not (HotMicToggle.OpenMicMode or "tap_silence"))
        {
            normalized = HotMicToggle.DefaultFallbackMode;
        }

        if (string.Equals(_snapshot.Ui?.RecordingMode, normalized, StringComparison.Ordinal))
        {
            return;
        }

        _snapshot = _snapshot with
        {
            Ui = (_snapshot.Ui ?? new UiSettingsView()) with { RecordingMode = normalized },
        };
        _live.ApplySnapshot(_snapshot);
        OnPropertyChanged(nameof(Snapshot));
        OnPropertyChanged(nameof(IsHotMicOn));
    }

    public void ShowOnboarding(OnboardingViewModel? vm = null)
    {
        if (vm is not null && !ReferenceEquals(_onboarding, vm))
        {
            AttachOnboarding(vm);
        }

        if (_onboarding is null)
        {
            return;
        }

        IsProfileMenuOpen = false;
        IsOnboardingOpen = true;
    }

    public void HideOnboarding()
    {
        IsOnboardingOpen = false;
    }

    private void AttachOnboarding(OnboardingViewModel onboarding)
    {
        DetachOnboarding();
        _onboarding = onboarding;
        _onboarding.OnboardingFinished += OnOnboardingClosed;
        _onboarding.OnboardingSkipped += OnOnboardingClosed;
        OnPropertyChanged(nameof(Onboarding));
    }

    private void DetachOnboarding()
    {
        if (_onboarding is null)
        {
            return;
        }

        _onboarding.OnboardingFinished -= OnOnboardingClosed;
        _onboarding.OnboardingSkipped -= OnOnboardingClosed;
    }

    private void OnOnboardingClosed(object? sender, EventArgs e)
    {
        if (!_dispatcher.CheckAccess())
        {
            _dispatcher.BeginInvoke(() => OnOnboardingClosed(sender, e));
            return;
        }

        IsOnboardingOpen = false;
    }

    /// <summary>
    /// Escape priority chain: onboarding overlay, settings keybind capture/sub-page, character history
    /// drawer, profile selector guide submenus/import popup, profile menu, live companion/overlay/gear diff,
    /// then the expanded profile selector. Returns true when the key was consumed.
    /// </summary>
    public bool HandleEscape()
    {
        if (IsOnboardingOpen && _onboarding is not null)
        {
            _onboarding.HandleEscape();
            return true;
        }

        if (_activeView == AppView.Settings && _settings.HandleEscape())
        {
            return true;
        }

        if (_activeView == AppView.Character && _character.HandleEscape())
        {
            return true;
        }

        if (_live.ProfileSelector.HandleSubmenuEscape())
        {
            return true;
        }

        if (IsProfileMenuOpen)
        {
            IsProfileMenuOpen = false;
            return true;
        }

        if (_activeView == AppView.Live && _live.HandleEscape())
        {
            return true;
        }

        if (_live.ProfileSelector.HandleEscape())
        {
            return true;
        }

        return false;
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        DetachOnboarding();
        _settings.Updates.PropertyChanged -= OnUpdatePropertyChanged;
        _settings.Dispose();
        _live.ProfileSelector.SwitchProfileRequested -= OnSwitchProfileRequested;
        _live.Dispose();
        _subscription?.Dispose();
        _subscription = null;
        _character.NavigateLiveRequested -= OnCharacterNavigateLiveRequested;
        _character.GearSlotSelected -= OnCharacterGearSlotSelected;
        _character.InterviewRequested -= OnCharacterInterviewRequested;
        _settings.Profiles.PersonalizeNewProfileRequested -= OnProfilePersonalizeRequested;
        _settings.Profiles.DismissNewProfilePersonalizationRequested -= OnProfileDismissRequested;
        _live.PropertyChanged -= OnLivePropertyChanged;
    }

    private void OnLivePropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (string.IsNullOrEmpty(e.PropertyName)
            || string.Equals(e.PropertyName, nameof(LiveViewModel.IsCompanionOpen), StringComparison.Ordinal))
        {
            OnPropertyChanged(nameof(CompanionOpen));
        }
    }

    private void OnSwitchProfileRequested()
    {
        IsProfileMenuOpen = true;
    }

    private void OnUpdatePropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (string.IsNullOrEmpty(e.PropertyName)
            || string.Equals(e.PropertyName, nameof(UpdateViewModel.IsUpdateAvailable), StringComparison.Ordinal))
        {
            OnPropertyChanged(nameof(HasAvailableUpdate));
            OnPropertyChanged(nameof(SettingsNavToolTip));
        }
    }

    private void OnUiEvent(UiEvent evt)
    {
        if (_disposed)
        {
            return;
        }

        if (evt is UiMicLevelEvent mic)
        {
            QueueMicLevel(mic.Level, mic.ElapsedSeconds);
            return;
        }

        _dispatcher.BeginInvoke(() => HandleUiEventOnUi(evt));
    }

    private void QueueMicLevel(double level, double elapsedSeconds)
    {
        Volatile.Write(ref _pendingMicLevel, level);
        Volatile.Write(ref _pendingMicElapsed, elapsedSeconds);
        if (Interlocked.Exchange(ref _micDispatchScheduled, 1) == 0)
        {
            if (_dispatcher.CheckAccess())
            {
                FlushMicLevel();
            }
            else
            {
                _dispatcher.BeginInvoke(FlushMicLevel);
            }
        }
    }

    private void FlushMicLevel()
    {
        Interlocked.Exchange(ref _micDispatchScheduled, 0);
        if (_disposed)
        {
            return;
        }

        double level = Volatile.Read(ref _pendingMicLevel);
        double elapsed = Volatile.Read(ref _pendingMicElapsed);
        _live.ApplyMicLevel(level, elapsed);
        _snapshot = _snapshot with
        {
            MicLevel = double.IsFinite(level) ? Math.Clamp(level, 0, 1) : 0,
            RecordingElapsedS = double.IsFinite(elapsed) && elapsed >= 0 ? elapsed : 0,
        };
    }

    private void HandleUiEventOnUi(UiEvent evt)
    {
        if (_disposed)
        {
            return;
        }

        switch (evt)
        {
            case UiSnapshotEvent snapshotEvent:
                ApplySnapshot(snapshotEvent.Snapshot);
                return;
            case UiStateEvent stateEvent:
                ApplyStateEvent(stateEvent);
                return;
            case UiClientLogEvent clientLogEvent:
                ApplyClientLogEvent(clientLogEvent.State);
                return;
            case UiPackLiveStateEvent packLiveStateEvent:
                _snapshot = _snapshot with { PackLiveState = packLiveStateEvent.State };
                _live.ApplyPackLiveState(packLiveStateEvent.State);
                return;
            case UiTokenEvent tokenEvent:
                if (!_live.ApplyToken(tokenEvent.TurnId, tokenEvent.Text))
                {
                    RefreshSnapshot();
                }

                return;
            case UiTrade2SearchEvent trade2Event:
                if (!_live.ApplyTrade2Search(trade2Event.TurnId, trade2Event.Offer))
                {
                    RefreshSnapshot();
                }

                return;
            case UiWikiKnowledgeEvent wikiEvent:
                if (!_live.ApplyWikiKnowledge(wikiEvent.TurnId, wikiEvent.Knowledge))
                {
                    RefreshSnapshot();
                }

                return;
            case UiTurnDoneEvent turnDoneEvent:
                if (_live.ApplyTurnDone(turnDoneEvent))
                {
                    _snapshot = _snapshot with
                    {
                        TurnCount = turnDoneEvent.TurnCount,
                        MaxTurns = turnDoneEvent.MaxTurns,
                    };
                }
                else
                {
                    RefreshSnapshot();
                }

                return;
            case UiContextReloadedEvent contextReloaded:
                _live.ApplyContextReloaded(contextReloaded);
                _snapshot = _events is not null
                    ? _events.Snapshot
                    : _snapshot with
                    {
                        TurnCount = Math.Max(0, contextReloaded.TurnCount),
                        MaxTurns = contextReloaded.MaxTurns > 0
                            ? contextReloaded.MaxTurns
                            : _snapshot.MaxTurns,
                        ContextUsage = null,
                        CompactionMarkers = [.. _live.Markers],
                    };
                if (_snapshot.State == UiState.Ready)
                {
                    OnPropertyChanged(nameof(CanStopSpeaking));
                    OnPropertyChanged(nameof(TrayToolTip));
                }

                return;
            case UiSessionRestoredEvent:
            case UiSessionResetEvent:
                RefreshSnapshot();
                return;
            case UiStagingEvent stagingEvent:
                _snapshot = _snapshot with { Staging = stagingEvent.Staging };
                _live.ApplyStaging(stagingEvent.Staging);
                return;
            case UiGearUpdatedEvent gearEvent:
                _snapshot = _snapshot with { GearSlots = gearEvent.Slots };
                _character.UpdateGearSlots(gearEvent.Slots);
                _live.ApplyGearSlots(gearEvent.Slots);
                return;
            case UiSoulUpdatedEvent soulUpdated:
                _settings.Soul.ApplyExternalSoulUpdate(soulUpdated.Content);
                _character.SoulMemory.ApplyExternalSoulUpdate(soulUpdated.Content);
                _live.ApplySoulUpdated(soulUpdated);
                return;
            case UiProfilesUpdatedEvent:
                RefreshSnapshot();
                if (!_settings.Profiles.IsBusy)
                {
                    _settings.Profiles.RefreshProfiles();
                    _settings.Profiles.SetActiveProfile(_snapshot.ActiveProfile);
                }

                return;
            case UiContextUsageEvent:
            case UiLlmConfigEvent:
            case UiWarmupEvent:
            case UiSettingsEvent:
                RefreshSnapshot();
                return;
            default:
                RefreshSnapshot();
                return;
        }
    }

    private void ApplyStateEvent(UiStateEvent evt)
    {
        _snapshot = _snapshot with
        {
            State = evt.State,
            Mode = evt.Mode,
            Detail = evt.Detail ?? string.Empty,
            StartedAt = evt.StartedAt,
        };
        if (evt.State != UiState.Listening)
        {
            _snapshot = _snapshot with { MicLevel = 0, RecordingElapsedS = 0 };
        }

        if (evt.State != UiState.Error)
        {
            _snapshot = _snapshot with { Error = null };
        }

        _live.ApplyStateEvent(evt.State, evt.Mode, evt.Detail ?? string.Empty, evt.StartedAt);
        if (evt.State == UiState.Listening)
        {
            _settings.StopMicTest();
            _settings.StopVoicePreview();
        }

        OnPropertyChanged(nameof(CanStopSpeaking));
        OnPropertyChanged(nameof(TrayToolTip));
    }

    private void ApplyClientLogEvent(ClientLogState state)
    {
        _snapshot = _snapshot with { ClientLog = state };
        _live.ApplyClientLog(state);
        _settings.UpdateClientLog(state);
    }

    private void RefreshSnapshot()
    {
        if (_events is not null && !_disposed)
        {
            ApplySnapshot(_events.Snapshot);
        }
    }

    private void ApplyPendingCharacterRequests()
    {
        if (_pendingGearSlot is { Length: > 0 } slot)
        {
            if (_character.SelectGearSlot(slot))
            {
                _pendingGearSlot = null;
                _pendingCharacterTab = null;
            }
        }

        if (_pendingCharacterTab is { Length: > 0 } tab)
        {
            if (_character.SelectTab(tab))
            {
                _pendingCharacterTab = null;
            }
        }
    }

    private void EnsureViewInitialized(AppView view)
    {
        if (view == AppView.Settings)
        {
            _ = RunSafeAsync(() => _settings.EnsureLoadedAsync(), "settings");
        }
    }

    private async Task RunSafeAsync(Func<Task> action, string label)
    {
        try
        {
            await action().ConfigureAwait(true);
        }
        catch (Exception ex)
        {
            _toasts.ShowError($"Could not load {label}: {RelativeTimeFormatter.ErrorText(ex)}");
        }
    }

    private void NavigateParameter(object? parameter)
    {
        if (parameter is AppView view)
        {
            Navigate(view);
            return;
        }

        if (parameter is string text)
        {
            string normalized = text.Trim();
            if (IsMyBuildRoute(normalized))
            {
                ShowMyBuild();
                return;
            }

            if (IsLegacyBuildTabRoute(normalized))
            {
                ShowCharacterTab("mybuild");
                return;
            }

            if (TryParseView(normalized, out AppView parsed))
            {
                Navigate(parsed);
            }
        }
    }

    private static bool IsMyBuildRoute(string value)
    {
        return string.Equals(value, "My Build", StringComparison.OrdinalIgnoreCase)
            || string.Equals(value, "MyBuild", StringComparison.OrdinalIgnoreCase)
            || string.Equals(value, "Build", StringComparison.OrdinalIgnoreCase);
    }

    private static bool IsLegacyBuildTabRoute(string value)
    {
        return string.Equals(value, "Skills", StringComparison.OrdinalIgnoreCase)
            || string.Equals(value, "Skills & gems", StringComparison.OrdinalIgnoreCase)
            || string.Equals(value, "Passives", StringComparison.OrdinalIgnoreCase);
    }

    private static bool TryParseView(string value, out AppView view)
    {
        string normalized = value.Trim();
        if (normalized.Length == 0)
        {
            view = default;
            return false;
        }

        if (string.Equals(normalized, "Build Guide", StringComparison.OrdinalIgnoreCase)
            || string.Equals(normalized, "Guides", StringComparison.OrdinalIgnoreCase)
            || string.Equals(normalized, "BuildGuide", StringComparison.OrdinalIgnoreCase))
        {
            view = AppView.Guides;
            return true;
        }

        if (Enum.TryParse(normalized, ignoreCase: true, out AppView parsed)
            && Enum.IsDefined(parsed))
        {
            view = parsed;
            return true;
        }

        view = default;
        return false;
    }

    private void OnCharacterNavigateLiveRequested()
    {
        Navigate(AppView.Live);
    }

    private void OnCharacterInterviewRequested()
    {
        _ = StartPlayerProfileInterviewAsync(profileKey: null);
    }

    private void OnProfilePersonalizeRequested(string profileKey, string displayName)
    {
        _ = StartPlayerProfileInterviewAsync(profileKey);
    }

    private void OnProfileDismissRequested(string profileKey)
    {
        if (string.IsNullOrWhiteSpace(profileKey))
        {
            return;
        }

        _live.MarkPlayerProfilePromptDismissed(profileKey);
        _onDismissPlayerProfilePrompt?.Invoke(profileKey);
    }

    private async Task StartPlayerProfileInterviewAsync(string? profileKey)
    {
        if (!string.IsNullOrWhiteSpace(profileKey)
            && !string.Equals(profileKey, ActiveProfileKey, StringComparison.Ordinal))
        {
            try
            {
                await _profileDocuments.ActivateProfileAsync(profileKey).ConfigureAwait(true);
            }
            catch (Exception ex)
            {
                _toasts.ShowError($"Could not switch profile: {RelativeTimeFormatter.ErrorText(ex)}");
                return;
            }
        }

        Navigate(AppView.Live);
        try
        {
            await _orchestrator.StartPlayerProfileInterviewAsync(_live.SpeakTypedReplies).ConfigureAwait(true);
        }
        catch (Exception ex)
        {
            _toasts.ShowError(
                $"Could not start player profile interview: {RelativeTimeFormatter.ErrorText(ex)}");
        }
    }

    private void OnCharacterGearSlotSelected(string? slot)
    {
        SelectedGearSlot = slot;
    }

    private void OnQuickGameAdded(ProfileRecord record)
    {
        IsProfileMenuOpen = false;
        if (!_settings.Profiles.IsBusy && _settings.Profiles.IsAvailable)
        {
            _settings.Profiles.RefreshProfiles();
            _settings.Profiles.SetActiveProfile(record.Key);
        }

        Navigate(AppView.Live);
    }

    private void SyncProfileManagerWithSnapshot(IReadOnlyList<ProfileSummary> profiles, string activeKey)
    {
        if (!_settings.Profiles.IsAvailable || _settings.Profiles.IsBusy)
        {
            return;
        }

        bool needsRefresh = _settings.Profiles.Profiles.Count != profiles.Count;
        if (!needsRefresh)
        {
            for (int index = 0; index < profiles.Count; index++)
            {
                ProfileSummary expected = profiles[index];
                ProfileRowViewModel current = _settings.Profiles.Profiles[index];
                if (!string.Equals(current.Key, expected.Key, StringComparison.Ordinal)
                    || !string.Equals(current.DisplayName, expected.DisplayName, StringComparison.Ordinal))
                {
                    needsRefresh = true;
                    break;
                }
            }
        }

        if (needsRefresh)
        {
            _settings.Profiles.RefreshProfiles();
        }

        _settings.Profiles.SetActiveProfile(activeKey);
    }

    private void RefreshProfileMenuItems(IReadOnlyList<ProfileSummary> profiles, string activeKey)
    {
        bool changed = ProfileMenuItems.Count != profiles.Count;
        if (!changed)
        {
            for (int index = 0; index < profiles.Count; index++)
            {
                ProfileSummary item = profiles[index];
                ProfileMenuItemViewModel current = ProfileMenuItems[index];
                bool isActive = string.Equals(item.Key, activeKey, StringComparison.Ordinal);
                if (!string.Equals(current.Key, item.Key, StringComparison.Ordinal)
                    || !string.Equals(current.DisplayName, item.DisplayName ?? item.Key, StringComparison.Ordinal)
                    || current.IsActive != isActive)
                {
                    changed = true;
                    break;
                }
            }
        }

        if (!changed)
        {
            return;
        }

        ProfileMenuItems.Clear();
        foreach (ProfileSummary profile in profiles)
        {
            bool isActive = string.Equals(profile.Key, activeKey, StringComparison.Ordinal);
            ProfileMenuItems.Add(new ProfileMenuItemViewModel(this, profile, isActive));
        }
    }

    private void NotifyLayoutChanged()
    {
        OnPropertyChanged(nameof(Adaptive));
        OnPropertyChanged(nameof(AdaptiveState));
        OnPropertyChanged(nameof(SidebarWidth));
        OnPropertyChanged(nameof(SidebarWidthGridLength));
        OnPropertyChanged(nameof(ShowSidebarLabels));
        OnPropertyChanged(nameof(ShowShortcutHints));
        OnPropertyChanged(nameof(IsDockInBottomBar));
        OnPropertyChanged(nameof(IsDockInSidebar));
        OnPropertyChanged(nameof(IsWide));
        OnPropertyChanged(nameof(IsMedium));
        OnPropertyChanged(nameof(IsNarrow));
        OnPropertyChanged(nameof(IsCompact));
        OnPropertyChanged(nameof(SidebarContentAlignment));
        OnPropertyChanged(nameof(SidebarNavPadding));
        OnPropertyChanged(nameof(CompanionOpen));
        _live.ProfileSelector.SetRailCompact(!ShowSidebarLabels);
    }

    private void NotifyActiveViewChanged()
    {
        OnPropertyChanged(nameof(IsLiveView));
        OnPropertyChanged(nameof(IsCharacterView));
        OnPropertyChanged(nameof(IsSettingsView));
        OnPropertyChanged(nameof(LiveNavTag));
        OnPropertyChanged(nameof(SettingsNavTag));
    }
}

using System.Diagnostics;
using Backseat.App.Infrastructure;
using Backseat.Core.Contracts;
using Backseat.Core.Hotkeys;

namespace Backseat.App.ViewModels;

/// <summary>Settings payload applied when leaving Step 4 (Controls) of the onboarding wizard.</summary>
public sealed record OnboardingControlsApplyRequest(
    bool ControllerEnabled,
    string GlyphStyle,
    bool ApplySafePreset);

/// <summary>One keyboard hotkey summary row shown in the onboarding controls step.</summary>
public sealed record OnboardingHotkeyRow(
    string ActionTitle,
    string Description,
    string PrimaryKeyLabel,
    string? SecondaryKeyLabel = null);

/// <summary>One formatted controller chord row shown in the onboarding controls step.</summary>
public sealed record OnboardingControllerChordRow(
    string ActionTitle,
    string FormattedChord);

/// <summary>
/// ViewModel for Step 4 (Controls) of the tester onboarding wizard. Summarizes
/// the user's real keyboard hotkeys from config, offers the optional controller
/// toggle with glyph style selection, and formats live controller chords for
/// the active glyph family without requiring the Settings screen.
/// </summary>
public sealed class OnboardingControlsStepViewModel : ObservableObject, IDisposable
{
    public const string NoControllerDetectedText =
        "No controller detected yet (auto-connects when plugged in)";
    public const string ControllerConnectedFallbackText = "Controller connected";

    private static readonly (string ActionTitle, Func<ControllerHotkeysConfig, string?> Selector)[] ControllerChordDefinitions =
    [
        ("Talk", static cfg => cfg.Conversation),
        ("Talk + Screenshot", static cfg => cfg.PttVision),
        ("Stop speaking", static cfg => cfg.StopSpeaking),
        ("Mute / unmute voice", static cfg => cfg.ToggleMute),
        ("Voice + Clipboard", static cfg => cfg.PttClipboard),
        ("Voice only", static cfg => cfg.PttVoiceOnly),
        ("Stage screenshot", static cfg => cfg.SnapVision),
    ];

    private readonly IControllerHotkeyService? _controllerHotkeys;
    private readonly Func<OnboardingControlsApplyRequest, CancellationToken, Task>? _applySettingsAsync;
    private readonly IUiDispatcher _dispatcher;

    private AppConfig? _config;
    private ControllerStatusSnapshot? _controllerStatus;
    private bool _disposed;

    private bool _controllerEnabled;
    private string _glyphStyle = "auto";
    private bool _autoStageEnabled;

    public OnboardingControlsStepViewModel(
        IControllerHotkeyService? controllerHotkeys = null,
        Func<OnboardingControlsApplyRequest, CancellationToken, Task>? applySettingsAsync = null,
        IUiDispatcher? dispatcher = null)
    {
        _controllerHotkeys = controllerHotkeys;
        _applySettingsAsync = applySettingsAsync;
        _dispatcher = dispatcher ?? new ImmediateUiDispatcher();

        SelectGlyphStyleCommand = new RelayCommand<string>(style =>
        {
            if (!string.IsNullOrWhiteSpace(style))
            {
                GlyphStyle = style;
            }
        });

        if (_controllerHotkeys is not null)
        {
            _controllerStatus = _controllerHotkeys.CurrentStatus;
            _controllerHotkeys.StatusChanged += OnControllerStatusChanged;
        }
    }

    public RelayCommand<string> SelectGlyphStyleCommand { get; }

    public IReadOnlyList<OnboardingHotkeyRow> KeyboardRows
    {
        get
        {
            HotkeysConfig hotkeys = _config?.Hotkeys ?? new HotkeysConfig();
            return
            [
                new OnboardingHotkeyRow(
                    "Talk (Hands-free)",
                    "Press once to start talking; press again to stop. Automatically sends anything you staged.",
                    FormatHotkeyLabel(hotkeys.Conversation)),
                new OnboardingHotkeyRow(
                    "Talk + Screenshot",
                    "Hold while speaking to ask about what is on your screen right now.",
                    FormatHotkeyLabel(hotkeys.PttVision)),
                new OnboardingHotkeyRow(
                    "Screenshot only",
                    "Snaps and queues your screen without speaking, ready for your next spoken or typed question.",
                    FormatHotkeyLabel(hotkeys.SnapVision)),
                new OnboardingHotkeyRow(
                    "Stage clipboard item",
                    "Queues copied text (Ctrl+C) without speaking so you can stack multiple items to compare.",
                    FormatHotkeyLabel(hotkeys.SnapClipboard),
                    _autoStageEnabled ? "or automatic on Ctrl+C" : null),
            ];
        }
    }

    public string StopSpeakingHint
    {
        get
        {
            HotkeysConfig hotkeys = _config?.Hotkeys ?? new HotkeysConfig();
            string stopKey = FormatHotkeyLabelRaw(hotkeys.StopSpeaking);
            if (stopKey.Length == 0)
            {
                return "Stop speaking hotkey is unset. Every bind is customizable in Settings -> Hotkeys.";
            }

            return $"{stopKey} stops Backseat mid-sentence. Every bind is customizable in Settings -> Hotkeys.";
        }
    }

    public bool ControllerEnabled
    {
        get => _controllerEnabled;
        set
        {
            if (SetProperty(ref _controllerEnabled, value))
            {
                OnPropertyChanged(nameof(ControllerChordRows));
                OnPropertyChanged(nameof(SummaryLabel));
            }
        }
    }

    public bool IsControllerConnected => _controllerStatus?.HasConnectedController == true;

    public string ControllerStatusText
    {
        get
        {
            if (_controllerStatus?.HasConnectedController != true)
            {
                return NoControllerDetectedText;
            }

            string label = (_controllerStatus.ActiveDeviceLabel ?? string.Empty).Trim();
            return label.Length > 0 ? label : ControllerConnectedFallbackText;
        }
    }

    public string GlyphStyle
    {
        get => _glyphStyle;
        set
        {
            string normalized = NormalizeGlyphStyle(value);
            if (SetProperty(ref _glyphStyle, normalized))
            {
                OnPropertyChanged(nameof(ControllerChordRows));
                OnPropertyChanged(nameof(SummaryLabel));
            }
        }
    }

    public IReadOnlyList<OnboardingControllerChordRow> ControllerChordRows => BuildControllerChordRows();

    public string SummaryLabel
    {
        get
        {
            if (!_controllerEnabled)
            {
                return "Keyboard";
            }

            return $"Keyboard + {ResolveControllerFamilyLabel()}";
        }
    }

    public void LoadFromConfig(AppConfig config)
    {
        ArgumentNullException.ThrowIfNull(config);
        _config = config;
        _controllerEnabled = config.ControllerHotkeys?.Enabled ?? false;
        _glyphStyle = NormalizeGlyphStyle(config.ControllerHotkeys?.GlyphStyle);
        _autoStageEnabled = config.Poe2?.AutoStageCopiedItems ?? false;

        OnPropertyChanged(nameof(ControllerEnabled));
        OnPropertyChanged(nameof(GlyphStyle));
        OnPropertyChanged(nameof(KeyboardRows));
        OnPropertyChanged(nameof(StopSpeakingHint));
        OnPropertyChanged(nameof(ControllerChordRows));
        OnPropertyChanged(nameof(SummaryLabel));
    }

    public void UpdateAutoStageHint(bool autoStageEnabled)
    {
        _autoStageEnabled = autoStageEnabled;
        OnPropertyChanged(nameof(KeyboardRows));
    }

    public async Task<bool> ApplyAsync(CancellationToken ct = default)
    {
        var request = new OnboardingControlsApplyRequest(
            ControllerEnabled,
            GlyphStyle,
            ShouldApplySafePreset());

        if (_applySettingsAsync is null)
        {
            return true;
        }

        try
        {
            await _applySettingsAsync(request, ct).ConfigureAwait(true);
            return true;
        }
        catch (OperationCanceledException)
        {
            return false;
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            Trace.TraceWarning($"Applying onboarding controls settings failed: {ex.Message}");
            return false;
        }
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        if (_controllerHotkeys is not null)
        {
            _controllerHotkeys.StatusChanged -= OnControllerStatusChanged;
        }
    }

    private void OnControllerStatusChanged(ControllerStatusSnapshot status)
    {
        if (_disposed)
        {
            return;
        }

        void Apply()
        {
            if (_disposed)
            {
                return;
            }

            _controllerStatus = status;
            OnPropertyChanged(nameof(IsControllerConnected));
            OnPropertyChanged(nameof(ControllerStatusText));
            OnPropertyChanged(nameof(ControllerChordRows));
            OnPropertyChanged(nameof(SummaryLabel));
        }

        if (_dispatcher.CheckAccess())
        {
            Apply();
            return;
        }

        _dispatcher.BeginInvoke(Apply);
    }

    private bool ShouldApplySafePreset()
    {
        if (!_controllerEnabled)
        {
            return false;
        }

        ControllerHotkeysConfig configured = _config?.ControllerHotkeys ?? new ControllerHotkeysConfig();
        return AreControllerChordsBlank(configured);
    }

    private IReadOnlyList<OnboardingControllerChordRow> BuildControllerChordRows()
    {
        if (!_controllerEnabled)
        {
            return [];
        }

        ControllerHotkeysConfig chords = ResolveEffectiveControllerChords();
        string detectedFamily = _controllerStatus?.ActiveFamily ?? string.Empty;
        var rows = new List<OnboardingControllerChordRow>(ControllerChordDefinitions.Length);
        foreach ((string actionTitle, Func<ControllerHotkeysConfig, string?> selector) in ControllerChordDefinitions)
        {
            string formatted = FormatControllerChord(selector(chords), detectedFamily);
            if (formatted.Length > 0)
            {
                rows.Add(new OnboardingControllerChordRow(actionTitle, formatted));
            }
        }

        return rows;
    }

    private ControllerHotkeysConfig ResolveEffectiveControllerChords()
    {
        ControllerHotkeysConfig configured = _config?.ControllerHotkeys ?? new ControllerHotkeysConfig();
        return AreControllerChordsBlank(configured)
            ? ControllerHotkeysConfig.CreateSafePreset()
            : configured;
    }

    private string FormatControllerChord(string? rawChord, string detectedFamily)
    {
        if (string.IsNullOrWhiteSpace(rawChord))
        {
            return string.Empty;
        }

        if (!ControllerChordParser.TryParse(rawChord, out ControllerButtons buttons, out _))
        {
            return string.Empty;
        }

        if (buttons == ControllerButtons.None)
        {
            return string.Empty;
        }

        return ControllerChordParser.FormatDisplay(buttons, _glyphStyle, detectedFamily);
    }

    private string ResolveControllerFamilyLabel()
    {
        if (_glyphStyle == "auto")
        {
            string family = (_controllerStatus?.ActiveFamily ?? string.Empty).Trim().ToLowerInvariant();
            return family switch
            {
                "playstation" or "ps" => "PlayStation",
                "nintendo" or "switch" => "Nintendo",
                "xbox" => "Xbox",
                _ => "Controller",
            };
        }

        return _glyphStyle switch
        {
            "playstation" => "PlayStation",
            "nintendo" => "Nintendo",
            "xbox" => "Xbox",
            _ => "Controller",
        };
    }

    private static bool AreControllerChordsBlank(ControllerHotkeysConfig cfg)
    {
        return string.IsNullOrWhiteSpace(cfg.Conversation)
            && string.IsNullOrWhiteSpace(cfg.PttVision)
            && string.IsNullOrWhiteSpace(cfg.PttClipboard)
            && string.IsNullOrWhiteSpace(cfg.PttVoiceOnly)
            && string.IsNullOrWhiteSpace(cfg.StopSpeaking)
            && string.IsNullOrWhiteSpace(cfg.ToggleMute)
            && string.IsNullOrWhiteSpace(cfg.SnapVision);
    }

    private static string NormalizeGlyphStyle(string? value)
    {
        string normalized = (value ?? string.Empty).Trim().ToLowerInvariant();
        return normalized is "xbox" or "playstation" or "nintendo" ? normalized : "auto";
    }

    private static string FormatHotkeyLabel(string? raw)
    {
        string formatted = FormatHotkeyLabelRaw(raw);
        return formatted.Length > 0 ? formatted : "Not set";
    }

    private static string FormatHotkeyLabelRaw(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw))
        {
            return string.Empty;
        }

        var parts = new List<string>();
        foreach (string rawPart in raw.Split('+'))
        {
            string token = rawPart.Trim();
            if (token.Length == 0)
            {
                continue;
            }

            parts.Add(token.ToUpperInvariant() switch
            {
                "CTRL" or "CONTROL" => "Ctrl",
                "SHIFT" => "Shift",
                "ALT" => "Alt",
                "WIN" or "WINDOWS" or "META" or "SUPER" => "Win",
                "SPACE" => "Space",
                "ENTER" or "RETURN" => "Enter",
                "TAB" => "Tab",
                "ESC" or "ESCAPE" => "Escape",
                _ => token.ToUpperInvariant(),
            });
        }

        return string.Join("+", parts);
    }
}

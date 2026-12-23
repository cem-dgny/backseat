namespace Backseat.Core.Contracts;

[Flags]
public enum ControllerButtons : uint
{
    None = 0,
    DpadUp = 1u << 0,
    DpadDown = 1u << 1,
    DpadLeft = 1u << 2,
    DpadRight = 1u << 3,
    Menu = 1u << 4,       // XInput Start / PS Options / Switch Plus
    View = 1u << 5,       // XInput Back / PS Create / Switch Minus
    L3 = 1u << 6,
    R3 = 1u << 7,
    Lb = 1u << 8,
    Rb = 1u << 9,
    A = 1u << 10,         // PS Cross / Switch B
    B = 1u << 11,         // PS Circle / Switch A
    X = 1u << 12,         // PS Square / Switch Y
    Y = 1u << 13,         // PS Triangle / Switch X
    Lt = 1u << 14,        // Discretized with hysteresis (>= 140 down, <= 80 up)
    Rt = 1u << 15,        // Discretized with hysteresis
    Touchpad = 1u << 16,  // Wave 5 DualSense / DS4 HID
    MicMute = 1u << 17,   // Wave 5 DualSense HID
}

public sealed record GamepadSlotSnapshot(
    string DeviceId,
    int SlotIndex,
    string DisplayName,
    string DetectedFamily,
    bool Connected,
    uint PacketNumber,
    ControllerButtons Buttons);

public interface IGamepadStateProvider : IDisposable
{
    /// <summary>
    /// Samples controller snapshots. Implementations enforce disconnected-slot
    /// backoff (1 Hz) so empty slots do not stall USB/BT stacks.
    /// </summary>
    IReadOnlyList<GamepadSlotSnapshot> Poll(double monotonicSeconds);
}

public sealed record ControllerStatusSnapshot(
    bool Enabled,
    bool HasConnectedController,
    string? ActiveDeviceId,
    string ActiveDeviceLabel,
    string ActiveFamily,
    IReadOnlyList<GamepadSlotSnapshot> Devices);

public interface IControllerHotkeyService : IDisposable
{
    event Action<PttEvent>? PttReceived;
    event Action<ActionEvent>? ActionReceived;
    event Action<ControllerStatusSnapshot>? StatusChanged;
    event Action<GamepadSlotSnapshot>? RawInputSampled; // Used by Recorder & Diagnostics only

    bool IsRunning { get; }
    ControllerStatusSnapshot CurrentStatus { get; }

    /// <summary>
    /// Suppresses live PttReceived/ActionReceived dispatch while the Settings
    /// Controller Chord Recorder is actively capturing a binding.
    /// </summary>
    bool SuppressDispatch { get; set; }

    void Start();
    void Stop();
    void Reload(ControllerHotkeysConfig cfg); // Validates first; starts/stops thread on Enabled toggle
}

public sealed class ControllerHotkeysConfig
{
    public bool Enabled { get; set; } = false;

    public string DeviceMode { get; set; } = "auto";

    public int DeviceSlot { get; set; } = 0;

    public string GlyphStyle { get; set; } = "auto";

    public string ActivationMode { get; set; } = "chord";

    public int HoldThresholdMs { get; set; } = 400;

    public string VoiceTriggerMode { get; set; } = "tap";

    public int PollHz { get; set; } = 60;

    public string Conversation { get; set; } = "";

    public string PttVision { get; set; } = "";

    public string PttClipboard { get; set; } = "";

    public string PttVoiceOnly { get; set; } = "";

    public string StopSpeaking { get; set; } = "";

    public string ToggleMute { get; set; } = "";

    public string SnapVision { get; set; } = "";

    public ControllerHotkeysConfig Clone() => new()
    {
        Enabled = Enabled,
        DeviceMode = DeviceMode,
        DeviceSlot = DeviceSlot,
        GlyphStyle = GlyphStyle,
        ActivationMode = ActivationMode,
        HoldThresholdMs = HoldThresholdMs,
        VoiceTriggerMode = VoiceTriggerMode,
        PollHz = PollHz,
        Conversation = Conversation,
        PttVision = PttVision,
        PttClipboard = PttClipboard,
        PttVoiceOnly = PttVoiceOnly,
        StopSpeaking = StopSpeaking,
        ToggleMute = ToggleMute,
        SnapVision = SnapVision,
    };

    public static ControllerHotkeysConfig CreateSafePreset() => new()
    {
        Conversation = "VIEW+DPAD_UP",
        PttVision = "VIEW+DPAD_RIGHT",
        StopSpeaking = "VIEW+DPAD_DOWN",
        ToggleMute = "VIEW+DPAD_LEFT",
    };
}

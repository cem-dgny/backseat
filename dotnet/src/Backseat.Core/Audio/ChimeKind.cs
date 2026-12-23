namespace Backseat.Core.Audio;

/// <summary>
/// Named audio cues used by the runtime orchestrator. Each kind maps to one of
/// the synthesized cue specifications from the Python reference implementation.
/// </summary>
public enum ChimeKind
{
    Start,
    Send,
    Stage,
    Save,
    Error,
    Profile,
    Reset,
    Compact,
    NoSpeech,
    ControllerAck,
    MuteOn,
    MuteOff,
}

public static class ChimeKindExtensions
{
    public static string ToCueName(this ChimeKind kind) => kind switch
    {
        ChimeKind.Start => "ptt_vision_start",
        ChimeKind.Send => "ptt_clipboard_start",
        ChimeKind.Stage => "ptt_voice_start",
        ChimeKind.Save => "gear_saved",
        ChimeKind.Error => "error",
        ChimeKind.Profile => "profile_switch",
        ChimeKind.Reset => "memory_reset",
        ChimeKind.Compact => "ptt_stop",
        ChimeKind.NoSpeech => "ptt_stop",
        ChimeKind.ControllerAck => "controller_ack",
        ChimeKind.MuteOn => "mute_on",
        ChimeKind.MuteOff => "mute_off",
        _ => throw new ArgumentOutOfRangeException(nameof(kind), kind, "Unknown chime kind"),
    };
}

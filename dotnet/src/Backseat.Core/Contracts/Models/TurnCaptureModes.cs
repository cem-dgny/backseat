namespace Backseat.Core.Contracts;

/// <summary>
/// Canonical per-turn capture mode values persisted alongside chat turns.
/// Empty means legacy or non-capture turns whose UI falls back to the live
/// recording setting.
/// </summary>
public static class TurnCaptureModes
{
    public const string Hold = "hold";
    public const string Tap = "tap_silence";
    public const string OpenMic = "open_mic";
    public const string Conversation = "conversation";
    public const string Typed = "typed";

    public static string Normalize(string? mode)
    {
        string normalized = (mode ?? string.Empty).Trim().ToLowerInvariant();
        return normalized switch
        {
            "hold" or "hold_to_talk" => Hold,
            "tap_silence" or "tap_to_talk" => Tap,
            "open_mic" or "hands_free" or "hands-free" => OpenMic,
            "conversation" or "hands_free_conversation" => Conversation,
            "typed" => Typed,
            _ => string.Empty,
        };
    }
}

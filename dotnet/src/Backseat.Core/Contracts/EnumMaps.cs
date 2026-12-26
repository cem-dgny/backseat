namespace Backseat.Core.Contracts;

/// <summary>
/// Explicit wire-string maps for frozen contract enums. Contract strings are
/// never produced with ToString().ToLowerInvariant().
/// </summary>
public static class ContractEnumMaps
{
    public static string ToWire(this PttMode value) => value switch
    {
        PttMode.Vision => "vision",
        PttMode.Clipboard => "clipboard",
        PttMode.Voice => "voice",
        PttMode.Typed => "typed",
        _ => throw new ArgumentOutOfRangeException(nameof(value), value, "Unknown PttMode."),
    };

    public static string ToWire(this PttAction value) => value switch
    {
        PttAction.Press => "press",
        PttAction.Release => "release",
        _ => throw new ArgumentOutOfRangeException(nameof(value), value, "Unknown PttAction."),
    };

    public static string ToWire(this UiState value) => value switch
    {
        UiState.Starting => "starting",
        UiState.Ready => "ready",
        UiState.Listening => "listening",
        UiState.Thinking => "thinking",
        UiState.Speaking => "speaking",
        UiState.Error => "error",
        _ => throw new ArgumentOutOfRangeException(nameof(value), value, "Unknown UiState."),
    };

    public static string ToWire(this MemoryOrigin value) => value switch
    {
        MemoryOrigin.Agent => "agent",
        MemoryOrigin.Ui => "ui",
        MemoryOrigin.Hotkey => "hotkey",
        MemoryOrigin.Cli => "cli",
        MemoryOrigin.Undo => "undo",
        MemoryOrigin.Compaction => "compaction",
        MemoryOrigin.Reset => "reset",
        MemoryOrigin.Recovered => "recovered",
        _ => throw new ArgumentOutOfRangeException(nameof(value), value, "Unknown MemoryOrigin."),
    };

    public static string ToWire(this ChangeKind value) => value switch
    {
        ChangeKind.Gear => "gear",
        ChangeKind.Skills => "skills",
        ChangeKind.Passives => "passives",
        ChangeKind.Character => "character",
        ChangeKind.Loadout => "loadout",
        ChangeKind.Goals => "goals",
        ChangeKind.Notes => "notes",
        ChangeKind.Handoff => "handoff",
        ChangeKind.PlayerProfile => "player_profile",
        ChangeKind.Memory => "memory",
        ChangeKind.MemoryTopic => "memory_topic",
        ChangeKind.MemoryJournal => "memory_journal",
        ChangeKind.Soul => "soul",
        _ => throw new ArgumentOutOfRangeException(nameof(value), value, "Unknown ChangeKind."),
    };

    public static string ToWire(this CompactionReason value) => value switch
    {
        CompactionReason.Manual => "manual",
        CompactionReason.Voice => "voice",
        CompactionReason.TurnLimit => "turn_limit",
        CompactionReason.Idle => "idle",
        _ => throw new ArgumentOutOfRangeException(nameof(value), value, "Unknown CompactionReason."),
    };

    public static string ToWire(this SpeechDeviceMode value) => value switch
    {
        SpeechDeviceMode.Cuda => "cuda",
        SpeechDeviceMode.Cpu => "cpu",
        _ => throw new ArgumentOutOfRangeException(nameof(value), value, "Unknown SpeechDeviceMode."),
    };

    public static bool TryParsePttMode(string? wire, out PttMode value)
    {
        switch (wire)
        {
            case "vision": value = PttMode.Vision; return true;
            case "clipboard": value = PttMode.Clipboard; return true;
            case "voice": value = PttMode.Voice; return true;
            case "typed": value = PttMode.Typed; return true;
            default: value = default; return false;
        }
    }

    public static PttMode ParsePttMode(string wire) =>
        TryParsePttMode(wire, out PttMode value)
            ? value
            : throw new ArgumentException($"Unknown PttMode value: '{wire}'.", nameof(wire));

    public static bool TryParseUiState(string? wire, out UiState value)
    {
        switch (wire)
        {
            case "starting": value = UiState.Starting; return true;
            case "ready": value = UiState.Ready; return true;
            case "listening": value = UiState.Listening; return true;
            case "thinking": value = UiState.Thinking; return true;
            case "speaking": value = UiState.Speaking; return true;
            case "error": value = UiState.Error; return true;
            default: value = default; return false;
        }
    }

    public static UiState ParseUiState(string wire) =>
        TryParseUiState(wire, out UiState value)
            ? value
            : throw new ArgumentException($"Unknown UiState value: '{wire}'.", nameof(wire));

    public static bool TryParseMemoryOrigin(string? wire, out MemoryOrigin value)
    {
        switch (wire)
        {
            case "agent": value = MemoryOrigin.Agent; return true;
            case "ui": value = MemoryOrigin.Ui; return true;
            case "hotkey": value = MemoryOrigin.Hotkey; return true;
            case "cli": value = MemoryOrigin.Cli; return true;
            case "undo": value = MemoryOrigin.Undo; return true;
            case "compaction": value = MemoryOrigin.Compaction; return true;
            case "reset": value = MemoryOrigin.Reset; return true;
            case "recovered": value = MemoryOrigin.Recovered; return true;
            default: value = default; return false;
        }
    }

    public static MemoryOrigin ParseMemoryOrigin(string wire) =>
        TryParseMemoryOrigin(wire, out MemoryOrigin value)
            ? value
            : throw new ArgumentException($"Unknown MemoryOrigin value: '{wire}'.", nameof(wire));

    public static bool TryParseChangeKind(string? wire, out ChangeKind value)
    {
        switch (wire)
        {
            case "gear": value = ChangeKind.Gear; return true;
            case "skills": value = ChangeKind.Skills; return true;
            case "passives": value = ChangeKind.Passives; return true;
            case "character": value = ChangeKind.Character; return true;
            case "loadout": value = ChangeKind.Loadout; return true;
            case "goals": value = ChangeKind.Goals; return true;
            case "notes": value = ChangeKind.Notes; return true;
            case "handoff": value = ChangeKind.Handoff; return true;
            case "player_profile": value = ChangeKind.PlayerProfile; return true;
            case "memory": value = ChangeKind.Memory; return true;
            case "memory_topic": value = ChangeKind.MemoryTopic; return true;
            case "memory_journal": value = ChangeKind.MemoryJournal; return true;
            case "soul": value = ChangeKind.Soul; return true;
            default: value = default; return false;
        }
    }

    public static ChangeKind ParseChangeKind(string wire) =>
        TryParseChangeKind(wire, out ChangeKind value)
            ? value
            : throw new ArgumentException($"Unknown ChangeKind value: '{wire}'.", nameof(wire));

    public static bool TryParseCompactionReason(string? wire, out CompactionReason value)
    {
        switch (wire)
        {
            case "manual": value = CompactionReason.Manual; return true;
            case "voice": value = CompactionReason.Voice; return true;
            case "turn_limit": value = CompactionReason.TurnLimit; return true;
            case "idle": value = CompactionReason.Idle; return true;
            default: value = default; return false;
        }
    }

    public static CompactionReason ParseCompactionReason(string wire) =>
        TryParseCompactionReason(wire, out CompactionReason value)
            ? value
            : throw new ArgumentException($"Unknown CompactionReason value: '{wire}'.", nameof(wire));

    public static bool TryParseSpeechDeviceMode(string? wire, out SpeechDeviceMode value)
    {
        switch (wire)
        {
            case "cuda": value = SpeechDeviceMode.Cuda; return true;
            case "cpu": value = SpeechDeviceMode.Cpu; return true;
            default: value = default; return false;
        }
    }

    public static SpeechDeviceMode ParseSpeechDeviceMode(string wire) =>
        TryParseSpeechDeviceMode(wire, out SpeechDeviceMode value)
            ? value
            : throw new ArgumentException($"Unknown SpeechDeviceMode value: '{wire}'.", nameof(wire));
}

public static class CompactOutcomes
{
    public const string Done = "done";
    public const string Skipped = "skipped";
    public const string Failed = "failed";
    public const string Cancelled = "cancelled";
}

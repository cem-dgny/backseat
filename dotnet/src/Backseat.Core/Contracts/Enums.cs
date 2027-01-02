namespace Backseat.Core.Contracts;

public enum PttMode
{
    Vision,
    Clipboard,
    Voice,
    Typed,
}

public enum PttAction
{
    Press,
    Release,
}

public enum HotkeyActionKind
{
    StopSpeaking,
    SnapVision,
    SnapClipboard,
    SwitchProfile,
    ResetMemory,
    SaveGear,
    CompactSession,
    ToggleConversation,
    ToggleMute,
    ToggleMicMute,
    ToggleHotMic,
}

public enum UiState
{
    Starting,
    Ready,
    Listening,
    Thinking,
    Speaking,
    Error,
}

public enum MemoryOrigin
{
    Agent,
    Ui,
    Hotkey,
    Cli,
    Undo,
    Compaction,
    Reset,
    Recovered,
}

public enum ChangeKind
{
    Gear,
    Skills,
    Passives,
    Character,
    Loadout,
    Goals,
    Notes,
    Handoff,
    PlayerProfile,
    Memory,
    MemoryTopic,
    MemoryJournal,
    Soul,
}

public enum CompactionReason
{
    Manual,
    Voice,
    TurnLimit,
    Idle,
}

public enum SpeechDeviceMode
{
    Cuda,
    Cpu,
}

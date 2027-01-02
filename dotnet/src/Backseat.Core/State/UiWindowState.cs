using System.Text.Json.Serialization;

namespace Backseat.Core.State;

public sealed record UiWindowState
{
    public const int CompanionWidthMin = 260;
    public const int CompanionWidthDefault = 320;
    public const int CompanionWidthMax = 520;

    [JsonPropertyName("version")]
    public int Version { get; init; } = 1;

    [JsonPropertyName("left")]
    public int? Left { get; init; }

    [JsonPropertyName("top")]
    public int? Top { get; init; }

    [JsonPropertyName("width")]
    public int? Width { get; init; }

    [JsonPropertyName("height")]
    public int? Height { get; init; }

    [JsonPropertyName("window_state")]
    public string WindowState { get; init; } = "normal";

    [JsonPropertyName("physical_bounds")]
    public bool PhysicalBounds { get; init; }

    [JsonPropertyName("companion_visible")]
    public bool? CompanionVisible { get; init; }

    [JsonPropertyName("companion_width")]
    public int? CompanionWidth { get; init; }

    [JsonPropertyName("active_profile")]
    public string? ActiveProfile { get; init; }

    [JsonPropertyName("dismissed_player_profile_prompts")]
    public IReadOnlyList<string>? DismissedPlayerProfilePrompts { get; init; }

    [JsonPropertyName("onboarding_completed")]
    public bool OnboardingCompleted { get; init; }

    [JsonPropertyName("onboarding_dismissed")]
    public bool OnboardingDismissed { get; init; }

    [JsonPropertyName("last_selected_onboarding_path")]
    public string? LastSelectedOnboardingPath { get; init; }

    [JsonPropertyName("onboarding_version")]
    public int OnboardingVersion { get; init; }

    [JsonPropertyName("first_run_hints_dismissed")]
    public bool FirstRunHintsDismissed { get; init; }

    [JsonPropertyName("previous_recording_mode")]
    public string? PreviousRecordingMode { get; init; }

    public static int ClampCompanionWidth(int width) =>
        Math.Clamp(width, CompanionWidthMin, CompanionWidthMax);
}

public sealed record UiWindowStateLoadResult(UiWindowState State, bool Recovered);

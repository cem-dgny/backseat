using Backseat.Core.Contracts;

namespace Backseat.Core.Orchestration;

/// <summary>
/// Internal turn gate state mirroring Python <c>CopilotState</c>.
/// </summary>
public enum CopilotState
{
    Idle,
    Recording,
    Processing,
    Speaking,
}

public static class CopilotStateExtensions
{
    public static UiState ToUiState(this CopilotState state) => state switch
    {
        CopilotState.Idle => UiState.Ready,
        CopilotState.Recording => UiState.Listening,
        CopilotState.Processing => UiState.Thinking,
        CopilotState.Speaking => UiState.Speaking,
        _ => throw new ArgumentOutOfRangeException(nameof(state), state, "Unknown CopilotState."),
    };
}

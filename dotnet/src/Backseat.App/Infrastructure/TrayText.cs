using Backseat.Core.Contracts;
using Backseat.Windows.Interop;

namespace Backseat.App.Infrastructure;

/// <summary>
/// Pure tooltip text formatting for the system tray icon. Honors the
/// <see cref="TrayIconService.MaxTooltipLength"/> character limit and omits
/// the profile parenthetical when the display name is blank.
/// </summary>
public static class TrayText
{
    public static string FormatTooltip(UiState state, string? profileDisplayName)
    {
        string stateWord = state switch
        {
            UiState.Starting => "Starting",
            UiState.Ready => "Ready",
            UiState.Listening => "Listening",
            UiState.Thinking => "Thinking",
            UiState.Speaking => "Speaking",
            UiState.Error => "Error",
            _ => state.ToString(),
        };

        string profile = (profileDisplayName ?? string.Empty).Trim();
        string text = profile.Length == 0
            ? $"Backseat - {stateWord}"
            : $"Backseat - {stateWord} ({profile})";
        return text.Length > TrayIconService.MaxTooltipLength
            ? text[..TrayIconService.MaxTooltipLength]
            : text;
    }
}

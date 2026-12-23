using System.Globalization;
using Backseat.Core.Contracts;
using Backseat.Core.Hotkeys;

namespace Backseat.Windows.Input;

/// <summary>
/// Human-readable formatting for controller diagnostics and troubleshooting.
/// Produces plain text summaries of connected slots, the active controller, and
/// currently pressed buttons using controller-aware display labels.
/// </summary>
public static class ControllerDiagnostics
{
    public static string FormatSlot(GamepadSlotSnapshot slot, string glyphStyle = "auto")
    {
        ArgumentNullException.ThrowIfNull(slot);

        if (!slot.Connected)
        {
            return string.Create(
                CultureInfo.InvariantCulture,
                $"{slot.DisplayName} [{slot.DeviceId}] (disconnected)");
        }

        string pressed = FormatButtons(slot.Buttons, glyphStyle, slot.DetectedFamily);
        return string.Create(
            CultureInfo.InvariantCulture,
            $"{slot.DisplayName} [{slot.DeviceId}, {slot.DetectedFamily}] packet={slot.PacketNumber} pressed={pressed}");
    }

    public static string FormatSummary(ControllerStatusSnapshot status, string glyphStyle = "auto")
    {
        ArgumentNullException.ThrowIfNull(status);

        var lines = new List<string>
        {
            status.Enabled ? "Controller hotkeys: enabled" : "Controller hotkeys: disabled",
        };

        if (status.HasConnectedController && !string.IsNullOrWhiteSpace(status.ActiveDeviceId))
        {
            lines.Add(string.Create(
                CultureInfo.InvariantCulture,
                $"Active controller: {status.ActiveDeviceLabel} ({status.ActiveDeviceId})"));
        }
        else
        {
            lines.Add($"Active controller: {status.ActiveDeviceLabel}");
        }

        int connectedCount = 0;
        string activePressed = string.Empty;
        foreach (GamepadSlotSnapshot slot in status.Devices)
        {
            if (slot is null || !slot.Connected)
            {
                continue;
            }

            connectedCount++;
            lines.Add("  " + FormatSlot(slot, glyphStyle));
            if (string.Equals(slot.DeviceId, status.ActiveDeviceId, StringComparison.Ordinal))
            {
                activePressed = FormatButtons(slot.Buttons, glyphStyle, slot.DetectedFamily);
            }
        }

        lines.Add(string.Create(
            CultureInfo.InvariantCulture,
            $"Connected controllers: {connectedCount}"));

        if (connectedCount > 0)
        {
            string pressed = activePressed.Length > 0 ? activePressed : "none";
            lines.Add($"Active device pressed buttons: {pressed}");
        }

        return string.Join(Environment.NewLine, lines);
    }

    public static string FormatButtons(ControllerButtons buttons, string glyphStyle = "auto", string? detectedFamily = null)
    {
        string display = ControllerChordParser.FormatDisplay(buttons, glyphStyle, detectedFamily);
        return display.Length == 0 ? "none" : display;
    }
}

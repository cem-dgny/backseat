namespace Backseat.App.Infrastructure;

/// <summary>
/// Builds the compact Ready hint from the configured talk and screenshot keys,
/// shared by startup, the Live view, and the status dock.
/// </summary>
internal static class ReadyHintFormatter
{
    public static string Format(
        string? verb,
        string? visionKey,
        string? conversationKey,
        string? recordingMode = null)
    {
        string action = string.IsNullOrWhiteSpace(verb) ? "Hold" : verb.Trim();
        string vision = string.IsNullOrWhiteSpace(visionKey) ? "F9" : visionKey.Trim();
        string talk = (conversationKey ?? string.Empty).Trim().ToUpperInvariant();
        if (string.Equals(recordingMode?.Trim(), "open_mic", StringComparison.OrdinalIgnoreCase))
        {
            string openMicPart = $"Open Mic \u00b7 {vision} + Screenshot";
            return talk.Length == 0 ? openMicPart : $"{talk} Talk \u00b7 {openMicPart}";
        }

        string visionPart = $"{action} {vision} + Screenshot";
        return talk.Length == 0 ? visionPart : $"{talk} Talk \u00b7 {visionPart}";
    }
}

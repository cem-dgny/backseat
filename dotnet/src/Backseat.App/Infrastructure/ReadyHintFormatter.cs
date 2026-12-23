namespace Backseat.App.Infrastructure;

/// <summary>
/// Builds the compact two-key Ready hint (F8 Talk and F9 Talk + Screenshot)
/// shared by startup, the Live view, and the status dock.
/// </summary>
internal static class ReadyHintFormatter
{
    public static string Format(string? verb, string? visionKey, string? conversationKey)
    {
        string action = string.IsNullOrWhiteSpace(verb) ? "Hold" : verb.Trim();
        string vision = string.IsNullOrWhiteSpace(visionKey) ? "F9" : visionKey.Trim();
        string talk = (conversationKey ?? string.Empty).Trim().ToUpperInvariant();
        string visionPart = $"{action} {vision} + Screenshot";
        return talk.Length == 0 ? visionPart : $"{talk} Talk \u00b7 {visionPart}";
    }
}

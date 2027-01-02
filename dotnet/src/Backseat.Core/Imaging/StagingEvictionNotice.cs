namespace Backseat.Core.Imaging;

/// <summary>
/// Plain-English notice shown when adding a clipboard item evicts the oldest staged clip.
/// </summary>
public static class StagingEvictionNotice
{
    public static string Format(int maxStagedClips, IReadOnlyList<string>? evictedLabels)
    {
        if (evictedLabels is null || evictedLabels.Count == 0)
        {
            return "";
        }

        int limit = Math.Max(1, maxStagedClips);
        if (evictedLabels.Count > 1)
        {
            return $"{limit}-item limit reached; dropped {evictedLabels.Count} oldest items.";
        }

        string label = (evictedLabels[0] ?? "").Trim();
        return label.Length == 0
            ? $"{limit}-item limit reached; dropped oldest item."
            : $"{limit}-item limit reached; dropped oldest item ({label}).";
    }
}

using System.Globalization;
using System.Text.RegularExpressions;
using Backseat.Core.Contracts;

namespace Backseat.Core.Guides;

public sealed partial class BuildStageMatcher : IBuildStageMatcher
{
    public const int MaxHighlights = 4;
    public const int MaxHighlightLength = 120;
    public const int MaxMatchZoneLength = 40;

    private const string MatchSeparator = "\u00b7";

    private static readonly (string Bucket, string[] Keywords)[] ZoneKeywordBuckets =
    [
        ("endgame", ["hideout", "atlas", "waystone", "breach", "delirium", "ritual", "expedition", "arbiter", "citadel", "pinnacle", "map device", "burning monolith"]),
        ("cruel", ["cruel", "interlude"]),
        ("act3", ["jungle", "utzaal", "ziggurat", "vaal", "azmerian", "infested barrens", "chittering hollow", "matlan", "temple of kopec", "mekoatl", "drowned city", "tribal grounds"]),
        ("act2", ["vastiri", "ardura", "traitor's passage", "halani", "mastodon", "titan grotto", "dreadnought", "deshar", "sunspear"]),
        ("act1", ["clearfell", "riverbank", "grelwood", "red vale", "grim tangle", "cemetery of the eternals", "tomb of the consort", "ogham", "manor ramparts"]),
    ];

    private static readonly Regex Act1TokenRegex = TokenRegex(@"\bact\s*(?:1|i)\b");
    private static readonly Regex Act2TokenRegex = TokenRegex(@"\bact\s*(?:2|ii)\b");
    private static readonly Regex Act3TokenRegex = TokenRegex(@"\bact\s*(?:3|iii)\b");
    private static readonly Regex CruelTokenRegex = TokenRegex(@"\b(?:act\s*4|cruel|interlude)\b");
    private static readonly Regex EndgameTokenRegex = TokenRegex(@"\b(?:endgames?|maps?|mapping|atlas|waystones?)\b");
    private static readonly Regex ExplicitRangeRegex = TokenRegex(@"\b(?:lvl|level|lv)\.?\s*(\d+)\s*(?:-|to)\s*(\d+)\b");
    private static readonly Regex ExplicitPlusRegex = TokenRegex(@"\b(?:lvl|level|lv)\.?\s*(\d+)\s*\+");
    private static readonly Regex WhitespaceRegex = new(@"[ \t\r\n\f\v]+", RegexOptions.CultureInvariant);

    public ActiveBuildStageInfo? Match(string? markdown, ClientLogState? live)
    {
        if (live is null || !live.Connected)
        {
            return null;
        }

        if (string.IsNullOrWhiteSpace(markdown))
        {
            return null;
        }

        IReadOnlyList<BuildStage> stages = BuildStageParser.Parse(markdown);
        if (stages.Count == 0)
        {
            return null;
        }

        if (string.IsNullOrWhiteSpace(live.Zone) && live.AreaLevel is null && live.Level is null)
        {
            return null;
        }

        var trackable = new List<TrackableStage>(stages.Count);
        foreach (BuildStage stage in stages)
        {
            LevelRange? range = ParseExplicitRange(stage.Title, stage.Subtitle);
            string? stageBucket = ClassifyStage(stage.Title, range);
            trackable.Add(new TrackableStage(stage, range, stageBucket));
        }

        bool hasTrackable = false;
        foreach (TrackableStage stage in trackable)
        {
            if (stage.Bucket is not null)
            {
                hasTrackable = true;
                break;
            }
        }

        if (!hasTrackable)
        {
            return null;
        }

        string? bucket = AreaBucket(live.AreaLevel) ?? ZoneBucket(live.Zone);
        TrackableStage? selected = null;

        if (bucket is null && live.Level is int liveLevel)
        {
            foreach (TrackableStage stage in trackable)
            {
                if (stage.Bucket is not null
                    && stage.Range is LevelRange range
                    && range.Contains(liveLevel))
                {
                    bucket = stage.Bucket;
                    selected = stage;
                    break;
                }
            }
        }

        if (bucket is null)
        {
            return null;
        }

        if (selected is null)
        {
            var candidates = new List<TrackableStage>();
            foreach (TrackableStage stage in trackable)
            {
                if (string.Equals(stage.Bucket, bucket, StringComparison.Ordinal))
                {
                    candidates.Add(stage);
                }
            }

            if (candidates.Count == 0)
            {
                return null;
            }

            selected = candidates[0];
            if (live.Level is int level)
            {
                foreach (TrackableStage candidate in candidates)
                {
                    if (candidate.Range is LevelRange range && range.Contains(level))
                    {
                        selected = candidate;
                        break;
                    }
                }
            }
        }

        string nextMilestone = "";
        int selectedIndex = -1;
        for (int index = 0; index < trackable.Count; index++)
        {
            if (ReferenceEquals(trackable[index], selected))
            {
                selectedIndex = index;
                break;
            }
        }

        for (int index = selectedIndex + 1; index < trackable.Count; index++)
        {
            if (trackable[index].Bucket is not null)
            {
                nextMilestone = trackable[index].Stage.Title;
                break;
            }
        }

        var highlights = new List<string>(MaxHighlights);
        foreach (BuildSection section in selected.Stage.Sections)
        {
            foreach (BuildBullet bullet in section.Bullets)
            {
                if (highlights.Count >= MaxHighlights)
                {
                    break;
                }

                string label = bullet.Label ?? "";
                string detail = bullet.Detail ?? "";
                string text = label.Length > 0 && detail.Length > 0
                    ? $"{label}: {detail}"
                    : label.Length > 0
                        ? label
                        : detail;
                text = CollapseWhitespace(text.Replace("\u2014", "-", StringComparison.Ordinal));
                if (text.Length == 0)
                {
                    continue;
                }

                if (text.Length > MaxHighlightLength)
                {
                    text = text[..(MaxHighlightLength - 3)] + "...";
                }

                highlights.Add(text);
            }

            if (highlights.Count >= MaxHighlights)
            {
                break;
            }
        }

        string bucketLabel = BucketLabel(bucket);
        string matchReason;
        if (live.AreaLevel is int areaLevel)
        {
            matchReason = $"{bucketLabel} {MatchSeparator} Area {areaLevel.ToString(CultureInfo.InvariantCulture)}";
        }
        else if (!string.IsNullOrWhiteSpace(live.Zone))
        {
            string zone = CollapseWhitespace(live.Zone.Trim().Replace("\u2014", "-", StringComparison.Ordinal));
            if (zone.Length > MaxMatchZoneLength)
            {
                zone = zone[..MaxMatchZoneLength] + "...";
            }

            matchReason = $"{bucketLabel} {MatchSeparator} {zone}";
        }
        else if (live.Level is int levelValue)
        {
            matchReason = $"{bucketLabel} {MatchSeparator} Lv {levelValue.ToString(CultureInfo.InvariantCulture)}";
        }
        else
        {
            matchReason = bucketLabel;
        }

        return new ActiveBuildStageInfo
        {
            StageId = selected.Stage.Id,
            StageTitle = selected.Stage.Title,
            Bucket = bucket,
            MatchReason = matchReason,
            Highlights = highlights,
            NextMilestone = nextMilestone,
        };
    }

    private static Regex TokenRegex(string pattern)
    {
        return new Regex(pattern, RegexOptions.CultureInvariant, TimeSpan.FromMilliseconds(250));
    }

    private static string NormalizeTitle(string? title)
    {
        string normalized = (title ?? "")
            .Replace("\u2014", "-", StringComparison.Ordinal)
            .Replace("\u2013", "-", StringComparison.Ordinal)
            .Trim()
            .ToLowerInvariant();
        return CollapseWhitespace(normalized);
    }

    private static string CollapseWhitespace(string value)
    {
        return WhitespaceRegex.Replace(value, " ").Trim();
    }

    private static string? ClassifyStage(string? title, LevelRange? range)
    {
        string normalized = NormalizeTitle(title);
        try
        {
            if (Act1TokenRegex.IsMatch(normalized) || (range is LevelRange act1 && act1.Max <= 16))
            {
                return "act1";
            }

            if (Act2TokenRegex.IsMatch(normalized) || (range is LevelRange act2 && act2.Min is >= 17 and <= 32))
            {
                return "act2";
            }

            if (Act3TokenRegex.IsMatch(normalized) || (range is LevelRange act3 && act3.Min is >= 33 and <= 45))
            {
                return "act3";
            }

            if (CruelTokenRegex.IsMatch(normalized) || (range is LevelRange cruel && cruel.Min is >= 46 and <= 64))
            {
                return "cruel";
            }

            if (EndgameTokenRegex.IsMatch(normalized) || (range is LevelRange endgame && endgame.Min >= 65))
            {
                return "endgame";
            }
        }
        catch (RegexMatchTimeoutException)
        {
            return null;
        }

        return null;
    }

    private static LevelRange? ParseExplicitRange(string? title, string? subtitle)
    {
        string text = NormalizeTitle($"{title ?? ""} {subtitle ?? ""}".Replace("\u2013", "-", StringComparison.Ordinal));
        if (text.Length == 0)
        {
            return null;
        }

        try
        {
            Match rangeMatch = ExplicitRangeRegex.Match(text);
            if (rangeMatch.Success
                && int.TryParse(rangeMatch.Groups[1].Value, NumberStyles.None, CultureInfo.InvariantCulture, out int min)
                && int.TryParse(rangeMatch.Groups[2].Value, NumberStyles.None, CultureInfo.InvariantCulture, out int max))
            {
                if (min > max)
                {
                    (min, max) = (max, min);
                }

                return new LevelRange(min, max);
            }

            Match plusMatch = ExplicitPlusRegex.Match(text);
            if (plusMatch.Success
                && int.TryParse(plusMatch.Groups[1].Value, NumberStyles.None, CultureInfo.InvariantCulture, out int start))
            {
                return new LevelRange(start, int.MaxValue);
            }
        }
        catch (RegexMatchTimeoutException)
        {
            return null;
        }

        return null;
    }

    private static string? AreaBucket(int? areaLevel)
    {
        if (areaLevel is not int level)
        {
            return null;
        }

        if (level >= 1 && level <= 16)
        {
            return "act1";
        }

        if (level >= 17 && level <= 32)
        {
            return "act2";
        }

        if (level >= 33 && level <= 45)
        {
            return "act3";
        }

        if (level >= 46 && level <= 64)
        {
            return "cruel";
        }

        if (level >= 65)
        {
            return "endgame";
        }

        return null;
    }

    private static string? ZoneBucket(string? zone)
    {
        if (string.IsNullOrWhiteSpace(zone))
        {
            return null;
        }

        string normalized = zone.ToLowerInvariant();
        foreach ((string bucket, string[] keywords) in ZoneKeywordBuckets)
        {
            foreach (string keyword in keywords)
            {
                if (normalized.Contains(keyword, StringComparison.Ordinal))
                {
                    return bucket;
                }
            }
        }

        return null;
    }

    private static string BucketLabel(string bucket)
    {
        return bucket switch
        {
            "act1" => "Act 1",
            "act2" => "Act 2",
            "act3" => "Act 3",
            "cruel" => "Cruel",
            "endgame" => "Endgame",
            _ => "",
        };
    }

    private readonly record struct LevelRange(int Min, int Max)
    {
        public bool Contains(int level) => level >= Min && level <= Max;
    }

    private sealed record TrackableStage(BuildStage Stage, LevelRange? Range, string? Bucket);
}

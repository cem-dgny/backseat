using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace Backseat.Core.Guides;

/// <summary>
/// Splits a stage-structured PoE2 build guide into compact prompt context:
/// the active stage plus the next stage, a compact stage index, and on-demand
/// stage lookup instead of dumping every stage on Turn 1.
/// </summary>
public static partial class BuildGuidePromptContext
{
    public const int MinStagesForCompaction = 3;

    public sealed record StageBlock
    {
        public string Title { get; init; } = "";
        public string DisplayTitle { get; init; } = "";
        public string Markdown { get; init; } = "";
    }

    public sealed record SplitBuildGuide
    {
        public string Leading { get; init; } = "";
        public IReadOnlyList<StageBlock> Stages { get; init; } = [];
        public string Trailing { get; init; } = "";
    }

    public sealed record ActiveStagePrompt
    {
        public string? Block { get; init; }
        public int ActiveIndex { get; init; } = -1;
        public int NextIndex { get; init; } = -1;
    }

    public static string CompactSystemPrompt(string markdown)
    {
        SplitBuildGuide guide = Split(markdown);
        if (guide.Stages.Count < MinStagesForCompaction)
        {
            return markdown;
        }

        var builder = new StringBuilder();
        if (guide.Leading.Length > 0)
        {
            builder.Append(guide.Leading.TrimEnd()).Append("\n\n");
        }

        builder.Append("## Build Guide Stage Index\n")
            .Append("Full Build Guide stages (")
            .Append(guide.Stages.Count.ToString(CultureInfo.InvariantCulture))
            .Append("): ")
            .Append(string.Join("; ", guide.Stages.Select(stage => stage.DisplayTitle)))
            .Append('\n')
            .Append("Only the active stage and next stage load by default. If the player asks about another ")
            .Append("stage or endgame, ask which stage (for example Act 4 or endgame); Backseat loads it ")
            .Append("from the full guide on demand.");
        if (guide.Trailing.Length > 0)
        {
            builder.Append("\n\n").Append(guide.Trailing.Trim());
        }

        return builder.ToString();
    }

    public static ActiveStagePrompt BuildActiveStagePrompt(
        SplitBuildGuide guide,
        ActiveBuildStageInfo? active)
    {
        if (guide.Stages.Count < MinStagesForCompaction)
        {
            return new ActiveStagePrompt();
        }

        (int activeIndex, int nextIndex) = ResolveActiveIndices(guide, active);
        if (activeIndex < 0)
        {
            return new ActiveStagePrompt();
        }

        StageBlock activeStage = guide.Stages[activeIndex];
        string reason = active is null || string.IsNullOrWhiteSpace(active.MatchReason)
            ? "first stage, live stage not available"
            : active.MatchReason.Replace("\u2014", "-");
        var builder = new StringBuilder();
        builder.AppendLine("[BUILD GUIDE: ACTIVE STAGE AND NEXT STAGE]")
            .Append("Active stage: ").Append(activeStage.DisplayTitle).Append(" (").Append(reason).AppendLine(").");
        if (nextIndex >= 0)
        {
            builder.Append("Next stage: ").Append(guide.Stages[nextIndex].DisplayTitle).AppendLine(".");
        }

        builder.AppendLine(
                "Only the active stage and the next stage are loaded. If the player asks about another "
                + "stage or endgame, ask which stage and it will be loaded.")
            .AppendLine("<<<")
            .Append(activeStage.Markdown.Trim());
        if (nextIndex >= 0)
        {
            builder.AppendLine().AppendLine("---").AppendLine().Append(guide.Stages[nextIndex].Markdown.Trim());
        }

        builder.AppendLine().AppendLine(">>>").Append("[/BUILD GUIDE]");
        return new ActiveStagePrompt
        {
            Block = builder.ToString(),
            ActiveIndex = activeIndex,
            NextIndex = nextIndex,
        };
    }

    public static string? BuildRequestedStagesBlock(
        SplitBuildGuide guide,
        string? transcript,
        int activeIndex,
        int nextIndex)
    {
        if (guide.Stages.Count < MinStagesForCompaction || string.IsNullOrWhiteSpace(transcript))
        {
            return null;
        }

        string lower = transcript.Replace("\u2014", "-").ToLowerInvariant();
        var selected = new List<int>();
        void AddMatching(Func<StageBlock, bool> predicate)
        {
            for (int index = 0; index < guide.Stages.Count; index++)
            {
                if (predicate(guide.Stages[index]))
                {
                    AddIfNotLoaded(index, activeIndex, nextIndex, selected);
                }
            }
        }

        if (FullGuideRegex().IsMatch(lower))
        {
            for (int index = 0; index < guide.Stages.Count; index++)
            {
                AddIfNotLoaded(index, activeIndex, nextIndex, selected);
            }
        }
        else
        {
            var requestedActs = new HashSet<string>(StringComparer.Ordinal);
            foreach (Match match in ActTokenRegex().Matches(lower))
            {
                string normalized = NormalizeActNumber(match.Groups[1].Value);
                if (normalized.Length > 0)
                {
                    requestedActs.Add(normalized);
                }
            }

            if (requestedActs.Count > 0)
            {
                AddMatching(stage => StageMatchesAnyAct(stage.Title, requestedActs));
            }

            if (EndgameRequestRegex().IsMatch(lower))
            {
                AddMatching(stage => EndgameStageTitleRegex().IsMatch(stage.Title));
            }

            if (CruelRequestRegex().IsMatch(lower))
            {
                AddMatching(stage => CruelStageTitleRegex().IsMatch(stage.Title));
            }

            AddMatching(stage =>
            {
                string display = stage.DisplayTitle.ToLowerInvariant();
                return display.Length >= 4 && lower.Contains(display, StringComparison.Ordinal);
            });
        }

        if (selected.Count == 0)
        {
            return null;
        }

        var builder = new StringBuilder();
        builder.AppendLine("[BUILD GUIDE: ON-DEMAND STAGES]")
            .Append("The player asked about: ")
            .Append(string.Join("; ", selected.Select(index => guide.Stages[index].DisplayTitle)))
            .AppendLine(".")
            .AppendLine("<<<");
        for (int i = 0; i < selected.Count; i++)
        {
            if (i > 0)
            {
                builder.AppendLine().AppendLine("---").AppendLine();
            }

            builder.Append(guide.Stages[selected[i]].Markdown.Trim());
        }

        builder.AppendLine().AppendLine(">>>").Append("[/BUILD GUIDE]");
        return builder.ToString();
    }

    public static SplitBuildGuide Split(string? markdown)
    {
        string normalized = (markdown ?? "")
            .Replace("\r\n", "\n", StringComparison.Ordinal)
            .Replace('\r', '\n');
        if (normalized.Trim().Length == 0)
        {
            return new SplitBuildGuide();
        }

        string[] lines = normalized.Split('\n');
        var headings = new List<HeadingLine>();
        bool inFence = false;
        for (int index = 0; index < lines.Length; index++)
        {
            if (lines[index].TrimStart().StartsWith("```", StringComparison.Ordinal))
            {
                inFence = !inFence;
                continue;
            }

            if (inFence)
            {
                continue;
            }

            Match match = HeadingLineRegex().Match(lines[index]);
            if (!match.Success || match.Groups[1].Value.Length < 2)
            {
                continue;
            }

            string title = CleanInline(match.Groups[2].Value);
            if (title.Length > 0)
            {
                headings.Add(new HeadingLine(index, match.Groups[1].Value.Length, title));
            }
        }

        List<HeadingLine> stageHeadings = headings.Where(heading => IsStageTitle(heading.Title)).ToList();
        if (stageHeadings.Count == 0)
        {
            return new SplitBuildGuide { Leading = normalized.Trim() };
        }

        var stages = new List<StageBlock>(stageHeadings.Count);
        var trailingParts = new List<string>();
        string leading = JoinLines(lines, 0, stageHeadings[0].LineIndex).Trim();
        for (int index = 0; index < stageHeadings.Count; index++)
        {
            HeadingLine heading = stageHeadings[index];
            int blockEnd = lines.Length;
            foreach (HeadingLine candidate in headings)
            {
                if (candidate.LineIndex > heading.LineIndex && candidate.Level <= heading.Level)
                {
                    blockEnd = candidate.LineIndex;
                    break;
                }
            }

            int nextStageStart = index + 1 < stageHeadings.Count ? stageHeadings[index + 1].LineIndex : lines.Length;
            blockEnd = Math.Min(blockEnd, nextStageStart);
            stages.Add(new StageBlock
            {
                Title = heading.Title,
                DisplayTitle = DisplayTitle(heading.Title),
                Markdown = JoinLines(lines, heading.LineIndex, blockEnd).Trim(),
            });
            if (blockEnd < nextStageStart)
            {
                string extra = JoinLines(lines, blockEnd, nextStageStart).Trim();
                if (extra.Length > 0)
                {
                    trailingParts.Add(extra);
                }
            }
        }

        return new SplitBuildGuide
        {
            Leading = leading,
            Stages = stages,
            Trailing = string.Join("\n\n", trailingParts),
        };
    }

    private static (int ActiveIndex, int NextIndex) ResolveActiveIndices(
        SplitBuildGuide guide,
        ActiveBuildStageInfo? active)
    {
        if (guide.Stages.Count == 0)
        {
            return (-1, -1);
        }

        int activeIndex = 0;
        if (active is not null)
        {
            int found = FindStageIndex(guide.Stages, active.StageTitle);
            if (found >= 0)
            {
                activeIndex = found;
            }
        }

        int nextIndex = -1;
        if (active is not null && !string.IsNullOrWhiteSpace(active.NextMilestone))
        {
            int found = FindStageIndex(guide.Stages, active.NextMilestone);
            if (found >= 0 && found != activeIndex)
            {
                nextIndex = found;
            }
        }

        if (nextIndex < 0 && activeIndex + 1 < guide.Stages.Count)
        {
            nextIndex = activeIndex + 1;
        }

        return (activeIndex, nextIndex);
    }

    private static int FindStageIndex(IReadOnlyList<StageBlock> stages, string? title)
    {
        string target = CleanInline(title ?? "");
        if (target.Length == 0)
        {
            return -1;
        }

        for (int index = 0; index < stages.Count; index++)
        {
            if (string.Equals(stages[index].Title, target, StringComparison.OrdinalIgnoreCase)
                || string.Equals(stages[index].DisplayTitle, target, StringComparison.OrdinalIgnoreCase))
            {
                return index;
            }
        }

        for (int index = 0; index < stages.Count; index++)
        {
            string display = stages[index].DisplayTitle;
            if (display.Length > 0
                && (display.Contains(target, StringComparison.OrdinalIgnoreCase)
                    || target.Contains(display, StringComparison.OrdinalIgnoreCase)))
            {
                return index;
            }
        }

        return -1;
    }

    private static void AddIfNotLoaded(int index, int activeIndex, int nextIndex, List<int> selected)
    {
        if (index != activeIndex && index != nextIndex && !selected.Contains(index))
        {
            selected.Add(index);
        }
    }

    private static bool StageMatchesAnyAct(string title, HashSet<string> acts)
    {
        foreach (Match match in ActTokenRegex().Matches(title))
        {
            string normalized = NormalizeActNumber(match.Groups[1].Value);
            if (normalized.Length > 0 && acts.Contains(normalized))
            {
                return true;
            }
        }

        return false;
    }

    private static string NormalizeActNumber(string raw)
    {
        return raw.Trim().ToLowerInvariant() switch
        {
            "one" => "1",
            "two" => "2",
            "three" => "3",
            "four" => "4",
            "five" => "5",
            "six" => "6",
            "seven" => "7",
            "eight" => "8",
            var digits => digits,
        };
    }

    private static bool IsStageTitle(string title)
    {
        string lower = title.Trim().ToLowerInvariant();
        return StageLeadRegex().IsMatch(lower)
            || (lower.StartsWith("active build", StringComparison.Ordinal)
                && ActiveBuildStageTokenRegex().IsMatch(lower));
    }

    private static string DisplayTitle(string title)
    {
        const string prefix = "active build:";
        string display = title.Trim();
        if (display.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
        {
            display = display[prefix.Length..].Trim();
        }

        return display.Length > 0 ? display : title;
    }

    private static string CleanInline(string value)
    {
        string cleaned = WhitespaceRegex().Replace(
            value
                .Replace("\u2014", " - ", StringComparison.Ordinal)
                .Replace("**", "", StringComparison.Ordinal)
                .Replace("__", "", StringComparison.Ordinal)
                .Replace("`", "", StringComparison.Ordinal)
                .Replace("*", "", StringComparison.Ordinal),
            " ").Trim();
        return TrailingColonRegex().Replace(cleaned, "").Trim();
    }

    private static string JoinLines(string[] lines, int start, int endExclusive)
    {
        return endExclusive <= start ? "" : string.Join("\n", lines, start, endExclusive - start);
    }

    private sealed record HeadingLine(int LineIndex, int Level, string Title);

    [GeneratedRegex(@"^(#{1,6})\s+(.*?)\s*#*\s*$", RegexOptions.CultureInvariant)]
    private static partial Regex HeadingLineRegex();

    [GeneratedRegex(@"\s+", RegexOptions.CultureInvariant)]
    private static partial Regex WhitespaceRegex();

    [GeneratedRegex(@":\s*$", RegexOptions.CultureInvariant)]
    private static partial Regex TrailingColonRegex();

    [GeneratedRegex(
        @"^(?:act\s*\d+\b|early\s+endgame\b|endgame\b|low\s+life\b|campaign\b|mapping\b|boss(?:ing)?\b|leveling\b|cruel\b|interlude\b|(?:lvl|level|lv)\.?\s*\d+\b)",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex StageLeadRegex();

    [GeneratedRegex(
        @"\b(?:act\s*\d+|early\s+endgame|endgame|cruel|interlude|campaign|leveling|mapping|bossing|low\s+life|(?:lvl|level|lv)\.?\s*\d+)\b",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex ActiveBuildStageTokenRegex();

    [GeneratedRegex(
        @"\bact\s*(\d+|one|two|three|four|five|six|seven|eight)\b",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex ActTokenRegex();

    [GeneratedRegex(
        @"\b(?:full|whole|entire|complete)\s+(?:build\s+)?guide\b|\ball\s+(?:the\s+)?stages\b|\bevery\s+stage\b|\beverything\s+in\s+(?:the\s+)?(?:build\s+)?guide\b",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex FullGuideRegex();

    [GeneratedRegex(
        @"\b(?:end\s*game|mapping|atlas|waystones?|low\s+life|pinnacle|bossing)\b",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex EndgameRequestRegex();

    [GeneratedRegex(
        @"\b(?:end\s*game|low\s+life|mapping|boss(?:ing)?)\b",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex EndgameStageTitleRegex();

    [GeneratedRegex(@"\b(?:cruel|interlude)\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex CruelRequestRegex();

    [GeneratedRegex(@"\b(?:cruel|interlude|act\s*4)\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex CruelStageTitleRegex();
}

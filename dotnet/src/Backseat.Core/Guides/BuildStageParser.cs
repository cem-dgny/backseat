using System.Text.RegularExpressions;

namespace Backseat.Core.Guides;

/// <summary>
/// Parses Markdown build guides into selectable stages with exact parity to
/// <c>parseBuildStages</c> and <c>parseBuildHighlights</c> in <c>ui/src</c>.
/// </summary>
public static partial class BuildStageParser
{
    private const int MaxHighlightSections = 2;

    private const int MaxHighlightBulletsPerSection = 4;

    public static IReadOnlyList<BuildStage> Parse(string? markdown)
    {
        string normalized = (markdown ?? "")
            .Replace("\r\n", "\n", StringComparison.Ordinal)
            .Replace("\r", "\n", StringComparison.Ordinal);
        normalized = HtmlCommentRegex().Replace(normalized, "");
        if (normalized.Trim().Length == 0)
        {
            return [];
        }

        string[] lines = normalized.Split('\n');
        DocTree tree = ParseDocTree(lines);
        var candidates = new List<StageBuilder>();

        CollectHeadingStages(tree.Sections, candidates);

        foreach (BoldStageGroup group in ExtractBoldStageGroups(lines))
        {
            ContentParsed parsed = ParseContentLines(group.Lines);
            var sections = new List<BuildSection>();
            if (parsed.Bullets.Count > 0 || parsed.Paragraphs.Count > 0)
            {
                sections.Add(new BuildSection
                {
                    Title = group.Subtitle.Length > 0 ? group.Subtitle : "Stage notes",
                    Bullets = parsed.Bullets,
                    Paragraphs = parsed.Paragraphs,
                });
            }

            candidates.Add(new StageBuilder
            {
                Title = group.Title,
                Subtitle = group.Subtitle,
                StartIndex = group.StartIndex,
                Sections = sections,
            });
        }

        List<StageBuilder> ordered = candidates.OrderBy(candidate => candidate.StartIndex).ToList();

        if (ordered.Count == 0)
        {
            var fallback = new List<StageBuilder>();
            List<DocSection> topSections = TopLevelSections(tree.Sections);
            if (topSections.Count > 0)
            {
                foreach (DocSection section in topSections)
                {
                    fallback.Add(new StageBuilder
                    {
                        Title = section.Title.Length > 0 ? section.Title : "Notes",
                        Subtitle = "",
                        Sections = CollectStageSections(section),
                    });
                }
            }
            else
            {
                ContentParsed parsed = ParseContentLines(tree.Preamble);
                if (parsed.Bullets.Count > 0 || parsed.Paragraphs.Count > 0)
                {
                    fallback.Add(new StageBuilder
                    {
                        Title = "Notes",
                        Subtitle = "",
                        Sections =
                        [
                            new BuildSection
                            {
                                Title = "Notes",
                                Bullets = parsed.Bullets,
                                Paragraphs = parsed.Paragraphs,
                            },
                        ],
                    });
                }
            }

            return AssignIds(fallback);
        }

        List<DocSection> gearSections = CollectGearSections(tree.Sections);
        foreach (StageBuilder stage in ordered)
        {
            string? target = GearTargetForStage(stage.Title);
            if (target is null)
            {
                continue;
            }

            foreach (DocSection gearSection in gearSections)
            {
                if (!string.Equals(GearGroupForSection(gearSection.Title), target, StringComparison.Ordinal))
                {
                    continue;
                }

                foreach (BuildSection section in CollectStageSections(gearSection))
                {
                    if (!stage.Sections.Any(existing =>
                        string.Equals(existing.Title, section.Title, StringComparison.Ordinal)))
                    {
                        stage.Sections.Add(section);
                    }
                }
            }
        }

        return AssignIds(ordered);
    }

    public static IReadOnlyList<BuildHighlightSection> ParseHighlights(string? content)
    {
        string markdown = content ?? "";
        IReadOnlyList<BuildStage> stages = Parse(markdown);
        List<BuildStage> usefulStages = stages
            .Where(stage => !PromptMetaHeadingRegex().IsMatch(stage.Title))
            .ToList();
        if (usefulStages.Count > 0)
        {
            BuildStage first = usefulStages[0];
            var sections = new List<BuildHighlightSection>();
            foreach (BuildSection section in first.Sections)
            {
                if (PromptMetaHeadingRegex().IsMatch(section.Title))
                {
                    continue;
                }

                List<string> bullets = section.Bullets
                    .Select(bullet => bullet.Label.Length > 0
                        ? $"{bullet.Label}: {bullet.Detail}"
                        : bullet.Detail)
                    .Where(text => text.Length > 0)
                    .Take(MaxHighlightBulletsPerSection)
                    .ToList();
                if (bullets.Count > 0)
                {
                    string heading = section.Title.Length > 0
                        && !string.Equals(section.Title, first.Title, StringComparison.Ordinal)
                        ? $"{first.Title} \u00b7 {section.Title}"
                        : first.Title;
                    sections.Add(new BuildHighlightSection
                    {
                        Heading = heading,
                        Bullets = bullets,
                    });
                }

                if (sections.Count >= MaxHighlightSections)
                {
                    break;
                }
            }

            if (sections.Count > 0)
            {
                return sections;
            }
        }

        var builders = new List<HighlightBuilder>();
        HighlightBuilder? current = null;
        foreach (string rawLine in Regex.Split(markdown, @"\r?\n"))
        {
            string line = rawLine.TrimEnd();
            Match headingMatch = FallbackHeadingRegex().Match(line);
            if (headingMatch.Success)
            {
                string heading = CleanMarkdownLine(headingMatch.Groups[1].Value);
                if (heading.Length > 0 && !PromptMetaHeadingRegex().IsMatch(heading))
                {
                    current = new HighlightBuilder { Heading = heading };
                    builders.Add(current);
                }
                else
                {
                    current = null;
                }

                continue;
            }

            if (current is null || current.Bullets.Count >= MaxHighlightBulletsPerSection)
            {
                continue;
            }

            if (FallbackBulletRegex().IsMatch(line))
            {
                string bullet = CleanMarkdownLine(line);
                if (bullet.Length > 0)
                {
                    current.Bullets.Add(bullet);
                }
            }
        }

        return builders
            .Where(builder => builder.Bullets.Count > 0)
            .Take(MaxHighlightSections)
            .Select(builder => new BuildHighlightSection
            {
                Heading = builder.Heading,
                Bullets = builder.Bullets,
            })
            .ToList();
    }

    private static string CleanInline(string value)
    {
        return WhitespaceRegex().Replace(
            value
                .Replace("\u2014", " - ", StringComparison.Ordinal)
                .Replace("**", "", StringComparison.Ordinal)
                .Replace("__", "", StringComparison.Ordinal)
                .Replace("`", "", StringComparison.Ordinal)
                .Replace("*", "", StringComparison.Ordinal),
            " ").Trim();
    }

    private static BuildBullet? ParseBulletLine(string raw)
    {
        Match boldMatch = BoldBulletRegex().Match(raw);
        if (boldMatch.Success)
        {
            string label = TrailingColonRegex()
                .Replace(CleanInline(boldMatch.Groups[1].Value), "")
                .Trim();
            string detail = CleanInline(boldMatch.Groups[2].Value);
            if (label.Length == 0 && detail.Length == 0)
            {
                return null;
            }

            return label.Length > 0
                ? new BuildBullet { Label = label, Detail = detail }
                : new BuildBullet { Label = detail, Detail = "" };
        }

        string cleaned = CleanInline(raw);
        if (cleaned.Length == 0)
        {
            return null;
        }

        if (UrlRegex().IsMatch(cleaned))
        {
            return new BuildBullet { Label = cleaned, Detail = "" };
        }

        int colonIndex = cleaned.IndexOf(':', StringComparison.Ordinal);
        if (colonIndex > 0 && colonIndex <= 72)
        {
            string label = cleaned[..colonIndex].Trim();
            string detail = cleaned[(colonIndex + 1)..].Trim();
            if (label.Length > 0 && detail.Length > 0)
            {
                return new BuildBullet { Label = label, Detail = detail };
            }
        }

        return new BuildBullet { Label = cleaned, Detail = "" };
    }

    private static ContentParsed ParseContentLines(IReadOnlyList<string> lines)
    {
        var parsed = new ContentParsed();
        var paragraphLines = new List<string>();

        void FlushParagraph()
        {
            if (paragraphLines.Count == 0)
            {
                return;
            }

            string text = CleanInline(string.Join(" ", paragraphLines));
            if (text.Length > 0)
            {
                parsed.Paragraphs.Add(text);
            }

            paragraphLines.Clear();
        }

        foreach (string rawLine in lines)
        {
            string trimmed = rawLine.Trim();
            if (trimmed.Length == 0)
            {
                FlushParagraph();
                continue;
            }

            if (trimmed.StartsWith("```", StringComparison.Ordinal))
            {
                FlushParagraph();
                continue;
            }

            if (HeadingPrefixRegex().IsMatch(trimmed))
            {
                FlushParagraph();
                string headingText = CleanInline(HeadingPrefixRegex().Replace(trimmed, "", 1));
                if (headingText.Length > 0)
                {
                    paragraphLines.Add(headingText);
                }

                continue;
            }

            Match bulletMatch = ContentBulletRegex().Match(trimmed);
            if (bulletMatch.Success)
            {
                FlushParagraph();
                BuildBullet? bullet = ParseBulletLine(bulletMatch.Groups[1].Value);
                if (bullet is not null)
                {
                    parsed.Bullets.Add(bullet);
                }

                continue;
            }

            paragraphLines.Add(QuoteStripRegex().Replace(trimmed, "", 1));
        }

        FlushParagraph();
        return parsed;
    }

    private static DocTree ParseDocTree(IReadOnlyList<string> lines)
    {
        var root = new DocSection { Level = 0, Title = "", StartIndex = -1 };
        var stack = new List<DocSection> { root };
        DocSection current = root;

        for (int index = 0; index < lines.Count; index++)
        {
            string line = lines[index];
            Match heading = HeadingLineRegex().Match(line);
            if (!heading.Success)
            {
                current.Lines.Add(line);
                continue;
            }

            int level = heading.Groups[1].Length;
            string title = TrailingColonRegex().Replace(CleanInline(heading.Groups[2].Value), "");
            while (stack.Count > 1 && stack[^1].Level >= level)
            {
                stack.RemoveAt(stack.Count - 1);
            }

            var node = new DocSection
            {
                Level = level,
                Title = title,
                StartIndex = index,
            };
            stack[^1].Children.Add(node);
            stack.Add(node);
            current = node;
        }

        return new DocTree(root.Lines, root.Children);
    }

    private static List<BoldStageGroup> ExtractBoldStageGroups(IReadOnlyList<string> lines)
    {
        var groups = new List<BoldStageGroup>();
        string headingContext = "";

        for (int index = 0; index < lines.Count; index++)
        {
            string line = lines[index];
            Match heading = HeadingLineRegex().Match(line);
            if (heading.Success)
            {
                headingContext = TrailingColonRegex().Replace(CleanInline(heading.Groups[2].Value), "");
                continue;
            }

            Match boldGroup = BoldGroupRegex().Match(line);
            if (!boldGroup.Success)
            {
                continue;
            }

            int indent = boldGroup.Groups[1].Length;
            string title = TrailingColonRegex().Replace(CleanInline(boldGroup.Groups[2].Value), "");
            if (title.Length == 0)
            {
                continue;
            }

            var childLines = new List<string>();
            int cursor = index + 1;
            while (cursor < lines.Count)
            {
                string next = lines[cursor];
                if (next.Trim().Length == 0)
                {
                    childLines.Add(next);
                    cursor++;
                    continue;
                }

                if (HeadingPrefixRegex().IsMatch(next))
                {
                    break;
                }

                int nextIndent = LeadingWhitespaceRegex().Match(next).Length;
                if (nextIndent <= indent)
                {
                    break;
                }

                childLines.Add(next);
                cursor++;
            }

            while (childLines.Count > 0 && childLines[^1].Trim().Length == 0)
            {
                childLines.RemoveAt(childLines.Count - 1);
            }

            int startIndex = index;
            index = cursor - 1;
            if (childLines.Count == 0)
            {
                continue;
            }

            groups.Add(new BoldStageGroup
            {
                Title = title,
                Subtitle = headingContext,
                Lines = childLines,
                StartIndex = startIndex,
            });
        }

        return groups;
    }

    private static bool IsStageHeading(string title)
    {
        return StageHeadingRegex().IsMatch(title.Trim());
    }

    private static List<BuildSection> CollectStageSections(DocSection section)
    {
        var sections = new List<BuildSection>();
        ContentParsed ownParsed = ParseContentLines(section.Lines);
        if (ownParsed.Bullets.Count > 0 || ownParsed.Paragraphs.Count > 0)
        {
            sections.Add(new BuildSection
            {
                Title = section.Title.Length > 0 ? section.Title : "Notes",
                Bullets = ownParsed.Bullets,
                Paragraphs = ownParsed.Paragraphs,
            });
        }

        foreach (DocSection child in section.Children)
        {
            sections.AddRange(CollectStageSections(child));
        }

        return sections;
    }

    private static void CollectHeadingStages(IReadOnlyList<DocSection> sections, List<StageBuilder> output)
    {
        foreach (DocSection section in sections)
        {
            if (IsStageHeading(section.Title))
            {
                output.Add(new StageBuilder
                {
                    Title = section.Title.Length > 0 ? section.Title : "Stage",
                    Subtitle = "",
                    StartIndex = section.StartIndex,
                    Sections = CollectStageSections(section),
                });
            }
            else
            {
                CollectHeadingStages(section.Children, output);
            }
        }
    }

    private static List<DocSection> CollectGearSections(IReadOnlyList<DocSection> sections)
    {
        var result = new List<DocSection>();
        foreach (DocSection section in sections)
        {
            if (GearOrEquipmentRegex().IsMatch(section.Title))
            {
                result.Add(section);
            }
            else
            {
                result.AddRange(CollectGearSections(section.Children));
            }
        }

        return result;
    }

    private static string? GearTargetForStage(string title)
    {
        string lower = title.ToLowerInvariant();
        if (ActStartRegex().IsMatch(lower)
            || lower.Contains("campaign", StringComparison.Ordinal)
            || lower.Contains("leveling", StringComparison.Ordinal))
        {
            return "campaign";
        }

        if (lower.Contains("endgame", StringComparison.Ordinal)
            || lower.Contains("low life", StringComparison.Ordinal)
            || lower.Contains("mapping", StringComparison.Ordinal)
            || lower.Contains("boss", StringComparison.Ordinal))
        {
            return "endgame";
        }

        return null;
    }

    private static string? GearGroupForSection(string title)
    {
        string lower = title.ToLowerInvariant();
        if (lower.Contains("campaign", StringComparison.Ordinal))
        {
            return "campaign";
        }

        if (lower.Contains("endgame", StringComparison.Ordinal)
            || lower.Contains("low life", StringComparison.Ordinal))
        {
            return "endgame";
        }

        return null;
    }

    private static string Slugify(string value)
    {
        return NonAlphanumericRunRegex()
            .Replace(value.ToLowerInvariant().Replace("&", " and ", StringComparison.Ordinal), "-")
            .Trim('-');
    }

    private static List<DocSection> TopLevelSections(IReadOnlyList<DocSection> sections)
    {
        if (sections.Count > 0 && sections.All(section => section.Level == 1))
        {
            var children = sections.SelectMany(section => section.Children).ToList();
            if (children.Count > 0)
            {
                return children;
            }
        }

        return [.. sections];
    }

    private static List<BuildStage> AssignIds(IReadOnlyList<StageBuilder> builders)
    {
        var used = new HashSet<string>(StringComparer.Ordinal);
        var stages = new List<BuildStage>(builders.Count);
        foreach (StageBuilder builder in builders)
        {
            string baseId = Slugify(builder.Title);
            if (baseId.Length == 0)
            {
                baseId = "stage";
            }

            string id = baseId;
            int suffix = 2;
            while (!used.Add(id))
            {
                id = $"{baseId}-{suffix}";
                suffix++;
            }

            stages.Add(new BuildStage
            {
                Id = id,
                Title = builder.Title,
                Subtitle = builder.Subtitle,
                Sections = builder.Sections,
            });
        }

        return stages;
    }

    private static string CleanMarkdownLine(string line)
    {
        string cleaned = LeadingBulletRegex().Replace(line, "");
        cleaned = BoldInlineRegex().Replace(cleaned, "$1");
        cleaned = BacktickRegex().Replace(cleaned, "$1");
        cleaned = InlineLinkRegex().Replace(cleaned, "$1");
        return cleaned.Trim();
    }

    private sealed class DocSection
    {
        public int Level { get; init; }

        public string Title { get; init; } = "";

        public int StartIndex { get; init; }

        public List<string> Lines { get; } = [];

        public List<DocSection> Children { get; } = [];
    }

    private sealed record DocTree(List<string> Preamble, List<DocSection> Sections);

    private sealed class BoldStageGroup
    {
        public string Title { get; init; } = "";

        public string Subtitle { get; init; } = "";

        public List<string> Lines { get; init; } = [];

        public int StartIndex { get; init; }
    }

    private sealed class StageBuilder
    {
        public string Title { get; init; } = "";

        public string Subtitle { get; init; } = "";

        public int StartIndex { get; init; }

        public List<BuildSection> Sections { get; init; } = [];
    }

    private sealed class HighlightBuilder
    {
        public string Heading { get; init; } = "";

        public List<string> Bullets { get; } = [];
    }

    private sealed class ContentParsed
    {
        public List<BuildBullet> Bullets { get; } = [];

        public List<string> Paragraphs { get; } = [];
    }

    [GeneratedRegex(@"<!--[\s\S]*?-->", RegexOptions.CultureInvariant)]
    private static partial Regex HtmlCommentRegex();

    [GeneratedRegex(@"\s+", RegexOptions.CultureInvariant)]
    private static partial Regex WhitespaceRegex();

    [GeneratedRegex(@"\s*", RegexOptions.CultureInvariant)]
    private static partial Regex LeadingWhitespaceRegex();

    [GeneratedRegex(@"^\*\*(.+?)\*\*\s*:?\s*(.*)$", RegexOptions.CultureInvariant)]
    private static partial Regex BoldBulletRegex();

    [GeneratedRegex(@":\s*$", RegexOptions.CultureInvariant)]
    private static partial Regex TrailingColonRegex();

    [GeneratedRegex(@"^https?://", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex UrlRegex();

    [GeneratedRegex(@"^#{1,6}\s+", RegexOptions.CultureInvariant)]
    private static partial Regex HeadingPrefixRegex();

    [GeneratedRegex(@"^(?:[-*+]|[0-9]+\.)\s+(.*)$", RegexOptions.CultureInvariant)]
    private static partial Regex ContentBulletRegex();

    [GeneratedRegex(@"^>\s?", RegexOptions.CultureInvariant)]
    private static partial Regex QuoteStripRegex();

    [GeneratedRegex(@"^(#{1,6})\s+(.*?)\s*#*\s*$", RegexOptions.CultureInvariant)]
    private static partial Regex HeadingLineRegex();

    [GeneratedRegex(@"^(\s*)[-*+]\s+\*\*(.+?)\*\*\s*:?\s*$", RegexOptions.CultureInvariant)]
    private static partial Regex BoldGroupRegex();

    [GeneratedRegex(
        @"^(act\s+[0-9]+\b|early\s+endgame\b|endgame\b|low\s+life\b|campaign\b|mapping\b|boss(?:ing)?\b|leveling\b)",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex StageHeadingRegex();

    [GeneratedRegex(@"\b(?:gear|equipment)\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex GearOrEquipmentRegex();

    [GeneratedRegex(@"^act\b", RegexOptions.CultureInvariant)]
    private static partial Regex ActStartRegex();

    [GeneratedRegex(@"[^a-z0-9]+", RegexOptions.CultureInvariant)]
    private static partial Regex NonAlphanumericRunRegex();

    [GeneratedRegex(
        @"^(voice\b|gameplay\b|lookup\b|response style|system prompt|rules\b)",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex PromptMetaHeadingRegex();

    [GeneratedRegex(@"^#{1,3}\s+(.+)$", RegexOptions.CultureInvariant)]
    private static partial Regex FallbackHeadingRegex();

    [GeneratedRegex(@"^-\s+", RegexOptions.CultureInvariant)]
    private static partial Regex FallbackBulletRegex();

    [GeneratedRegex(@"^\s*[-*]\s+", RegexOptions.CultureInvariant)]
    private static partial Regex LeadingBulletRegex();

    [GeneratedRegex(@"\*\*([^*]+)\*\*", RegexOptions.CultureInvariant)]
    private static partial Regex BoldInlineRegex();

    [GeneratedRegex(@"`([^`]+)`", RegexOptions.CultureInvariant)]
    private static partial Regex BacktickRegex();

    [GeneratedRegex(@"\[([^\]]+)\]\([^)]+\)", RegexOptions.CultureInvariant)]
    private static partial Regex InlineLinkRegex();
}

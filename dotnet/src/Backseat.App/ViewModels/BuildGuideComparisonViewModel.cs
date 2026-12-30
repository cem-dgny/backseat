using System.Collections.ObjectModel;
using System.Globalization;
using Backseat.App.Infrastructure;
using Backseat.Core.Contracts;
using Backseat.Core.Guides;
using Backseat.Core.Memory;

namespace Backseat.App.ViewModels;

/// <summary>
/// Snapshot of My Build facts used for a read-only comparison against the
/// active Build Guide stage. Carries no mutation commands.
/// </summary>
public sealed record BuildComparisonInput
{
    public IReadOnlyList<SkillView> Skills { get; init; } = [];

    public IReadOnlyList<PassiveNodeView> Keystones { get; init; } = [];

    public IReadOnlyList<PassiveNodeView> Notables { get; init; } = [];

    public IReadOnlyList<PassiveNodeView> Ascendancy { get; init; } = [];

    public IReadOnlyList<BuildDeviationView> Deviations { get; init; } = [];

    public bool HasBuildData =>
        Skills.Count > 0
        || Keystones.Count > 0
        || Notables.Count > 0
        || Ascendancy.Count > 0
        || Deviations.Count > 0;
}

public sealed class BuildComparisonRowViewModel
{
    public BuildComparisonRowViewModel(
        string title,
        string detail,
        string statusLabel,
        bool isMatch,
        bool isMissing,
        bool isDeviation)
    {
        Title = title;
        Detail = detail;
        StatusLabel = statusLabel;
        IsMatch = isMatch;
        IsMissing = isMissing;
        IsDeviation = isDeviation;
    }

    public string Title { get; }

    public string Detail { get; }

    public string StatusLabel { get; }

    public bool IsMatch { get; }

    public bool IsMissing { get; }

    public bool IsDeviation { get; }

    public bool IsNeutral => !IsMatch && !IsMissing && !IsDeviation;
}

/// <summary>
/// Read-only summary comparing the active Build Guide stage with the player's
/// My Build skills, key passives, and recorded intentional deviations. Never
/// exposes write-back commands or mutates Character Memory.
/// </summary>
public sealed class BuildGuideComparisonViewModel : ObservableObject
{
    private bool _hasComparison;
    private string _subtitle = "";
    private string _summaryText = "";
    private string _stageLabel = "";

    public ObservableCollection<BuildComparisonRowViewModel> Rows { get; } = [];

    public bool HasComparison
    {
        get => _hasComparison;
        private set => SetProperty(ref _hasComparison, value);
    }

    public string Subtitle
    {
        get => _subtitle;
        private set => SetProperty(ref _subtitle, value);
    }

    public string SummaryText
    {
        get => _summaryText;
        private set => SetProperty(ref _summaryText, value);
    }

    public string StageLabel
    {
        get => _stageLabel;
        private set => SetProperty(ref _stageLabel, value);
    }

    public void Update(
        BuildComparisonInput? input,
        BuildStage? stage,
        string guideName,
        bool canShow)
    {
        if (!canShow || input is null || !input.HasBuildData || stage is null || !StageHasContent(stage))
        {
            SetRows([], visible: false);
            Subtitle = "";
            SummaryText = "";
            StageLabel = "";
            return;
        }

        var rows = new List<BuildComparisonRowViewModel>();
        BuildStage stageValue = stage;
        string stageTitle = Clean(stageValue.Title);
        var skillMap = BuildSkillMap(input.Skills);
        var nodeSet = BuildNodeSet(input);
        var deviations = input.Deviations;

        foreach (BuildSection section in stageValue.Sections)
        {
            string title = Clean(section.Title);
            bool skillSection = IsSkillSection(title);
            bool passiveSection = !skillSection && IsPassiveSection(title);
            if (!skillSection && !passiveSection)
            {
                continue;
            }

            foreach (BuildBullet bullet in section.Bullets)
            {
                string label = Clean(bullet.Label);
                string detail = Clean(bullet.Detail);
                if (label.Length == 0 && detail.Length == 0)
                {
                    continue;
                }

                if (skillSection)
                {
                    AppendSkillRows(rows, label, detail, skillMap, deviations);
                }
                else
                {
                    AppendPassiveRows(rows, label, detail, nodeSet, deviations);
                }
            }

            if (passiveSection)
            {
                foreach (string paragraph in section.Paragraphs)
                {
                    AppendPassiveRows(rows, Clean(paragraph), "", nodeSet, deviations);
                }
            }
        }

        foreach (BuildDeviationView deviation in deviations)
        {
            string reason = Clean(deviation.Reason);
            string target = Clean(deviation.Target);
            string origin = deviation.IntentOrigin switch
            {
                IntentOrigin.ExplicitPlayer => "Player stated",
                IntentOrigin.Inferred => "Inferred",
                _ => deviation.Confidence == FactConfidence.Confirmed ? "Confirmed" : "Recorded",
            };
            string title = reason.Length > 0
                ? $"Intentional deviation: {reason}"
                : $"Intentional deviation: {target}";
            string detail = target.Length > 0
                && !string.Equals(target, reason, StringComparison.OrdinalIgnoreCase)
                ? $"{origin} \u00b7 {target}"
                : origin;
            rows.Add(new BuildComparisonRowViewModel(
                title,
                detail,
                "Intentional deviation",
                isMatch: false,
                isMissing: false,
                isDeviation: true));
        }

        int matchCount = rows.Count(row => row.IsMatch);
        int missingCount = rows.Count(row => row.IsMissing);
        int deviationCount = rows.Count(row => row.IsDeviation);
        var summaryParts = new List<string>(3);
        if (matchCount > 0)
        {
            summaryParts.Add(string.Create(CultureInfo.InvariantCulture, $"{matchCount} matching"));
        }

        if (missingCount > 0)
        {
            summaryParts.Add(string.Create(CultureInfo.InvariantCulture, $"{missingCount} missing"));
        }

        if (deviationCount > 0)
        {
            summaryParts.Add(string.Create(
                CultureInfo.InvariantCulture,
                $"{deviationCount} intentional deviation{(deviationCount == 1 ? "" : "s")}"));
        }

        string guide = Clean(guideName);
        Subtitle = guide.Length > 0
            ? $"Read-only check of {guide} against My Build."
            : "Read-only check against My Build.";
        StageLabel = stageTitle.Length > 0 ? $"Stage: {stageTitle}" : "";
        SummaryText = summaryParts.Count > 0 ? string.Join(" \u00b7 ", summaryParts) : "";
        SetRows(rows, visible: rows.Count > 0);
    }

    private void SetRows(IReadOnlyList<BuildComparisonRowViewModel> next, bool visible)
    {
        bool same = Rows.Count == next.Count;
        if (same)
        {
            for (int index = 0; index < next.Count; index++)
            {
                BuildComparisonRowViewModel left = Rows[index];
                BuildComparisonRowViewModel right = next[index];
                if (!string.Equals(left.Title, right.Title, StringComparison.Ordinal)
                    || !string.Equals(left.Detail, right.Detail, StringComparison.Ordinal)
                    || !string.Equals(left.StatusLabel, right.StatusLabel, StringComparison.Ordinal)
                    || left.IsMatch != right.IsMatch
                    || left.IsMissing != right.IsMissing
                    || left.IsDeviation != right.IsDeviation)
                {
                    same = false;
                    break;
                }
            }
        }

        if (!same)
        {
            Rows.Clear();
            foreach (BuildComparisonRowViewModel row in next)
            {
                Rows.Add(row);
            }
        }

        HasComparison = visible;
    }

    private static void AppendSkillRows(
        List<BuildComparisonRowViewModel> rows,
        string label,
        string detail,
        IReadOnlyDictionary<string, SkillView> skillMap,
        IReadOnlyList<BuildDeviationView> deviations)
    {
        ResolveSkillEntry(label, detail, skillMap, out string skillName, out IReadOnlyList<string> supports);
        if (skillName.Length == 0)
        {
            return;
        }

        if (!skillMap.TryGetValue(NormalizeKey(skillName), out SkillView? existing))
        {
            if (!IsDeviationCovered(deviations, skillName, ""))
            {
                rows.Add(new BuildComparisonRowViewModel(
                    skillName,
                    "Not in My Build",
                    "Missing",
                    isMatch: false,
                    isMissing: true,
                    isDeviation: false));
            }

            return;
        }

        var present = new List<string>();
        var missing = new List<string>();
        var intendedMissing = new List<string>();
        foreach (string support in supports)
        {
            if (existing.Supports.Any(item => string.Equals(
                    NormalizeKey(item),
                    NormalizeKey(support),
                    StringComparison.Ordinal)))
            {
                present.Add(support);
                continue;
            }

            if (IsDeviationCovered(deviations, skillName, support))
            {
                intendedMissing.Add(support);
            }
            else
            {
                missing.Add(support);
            }
        }

        if (missing.Count == 0)
        {
            string matchDetail;
            if (intendedMissing.Count > 0)
            {
                string matchedText = present.Count > 0
                    ? $"{string.Join(", ", present)} matched"
                    : "Skill is in My Build";
                matchDetail = $"{matchedText}; intentional deviation for {string.Join(", ", intendedMissing)}";
            }
            else
            {
                matchDetail = supports.Count > 0
                    ? $"Supports match: {string.Join(", ", supports)}"
                    : "Skill is in My Build";
            }

            rows.Add(new BuildComparisonRowViewModel(
                existing.Name,
                matchDetail,
                "Matches",
                isMatch: true,
                isMissing: false,
                isDeviation: false));
        }
        else
        {
            rows.Add(new BuildComparisonRowViewModel(
                existing.Name,
                $"Missing {string.Join(", ", missing)}",
                "Missing",
                isMatch: false,
                isMissing: true,
                isDeviation: false));
        }
    }

    private static void AppendPassiveRows(
        List<BuildComparisonRowViewModel> rows,
        string label,
        string detail,
        IReadOnlySet<string> nodeSet,
        IReadOnlyList<BuildDeviationView> deviations)
    {
        string text = label.Length > 0 ? label : detail;
        if (text.Length == 0)
        {
            return;
        }

        foreach (string rawName in SplitNames(text))
        {
            string name = Clean(rawName);
            if (name.Length == 0)
            {
                continue;
            }

            if (nodeSet.Contains(NormalizeKey(name)))
            {
                rows.Add(new BuildComparisonRowViewModel(
                    name,
                    "In My Build",
                    "Matches",
                    isMatch: true,
                    isMissing: false,
                    isDeviation: false));
            }
            else if (!IsDeviationCovered(deviations, name, ""))
            {
                rows.Add(new BuildComparisonRowViewModel(
                    name,
                    "Not in My Build",
                    "Missing",
                    isMatch: false,
                    isMissing: true,
                    isDeviation: false));
            }
        }
    }

    private static void ResolveSkillEntry(
        string label,
        string detail,
        IReadOnlyDictionary<string, SkillView> skillMap,
        out string skillName,
        out IReadOnlyList<string> supports)
    {
        skillName = label;
        string supportsText = detail;
        if (detail.Length > 0 && TrySplitPrefix(detail, out string prefix, out string rest))
        {
            bool labelIsKnown = label.Length > 0 && skillMap.ContainsKey(NormalizeKey(label));
            bool labelIsGeneric = label.Length == 0 || IsGenericSkillLabel(label);
            if ((labelIsGeneric || !labelIsKnown)
                && (prefix.Length > 0)
                && (!labelIsKnown || skillMap.ContainsKey(NormalizeKey(prefix))))
            {
                skillName = prefix;
                supportsText = rest;
            }
        }
        else if (label.Length > 0 && detail.Length > 0 && IsGenericSkillLabel(label))
        {
            supportsText = detail;
        }

        skillName = Clean(skillName);
        supports = SplitSupports(supportsText);
    }

    private static bool TrySplitPrefix(string text, out string prefix, out string rest)
    {
        int colon = text.IndexOf(':', StringComparison.Ordinal);
        if (colon > 0 && colon < text.Length - 1)
        {
            prefix = Clean(text[..colon]);
            rest = Clean(text[(colon + 1)..]);
            return prefix.Length > 0;
        }

        int dash = text.IndexOf(" - ", StringComparison.Ordinal);
        if (dash > 0)
        {
            prefix = Clean(text[..dash]);
            rest = Clean(text[(dash + 3)..]);
            return prefix.Length > 0;
        }

        prefix = "";
        rest = text;
        return false;
    }

    private static bool IsGenericSkillLabel(string label)
    {
        string key = NormalizeKey(label);
        return key is "main skill" or "main skills" or "primary skill" or "skill" or "skills"
            or "links" or "main links" or "skill links" or "skill gem" or "skill gems"
            or "main skill links" or "main skills and links" or "main skills & links";
    }

    private static IReadOnlyList<string> SplitSupports(string text)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return [];
        }

        string normalized = text.Replace(" and ", ",", StringComparison.OrdinalIgnoreCase);
        var result = new List<string>();
        foreach (string raw in normalized.Split([',', '+', '/', ';', '&'], StringSplitOptions.RemoveEmptyEntries))
        {
            string value = Clean(raw);
            if (value.Length == 0 || IsGenericSupportWord(value))
            {
                continue;
            }

            if (!result.Contains(value, StringComparer.OrdinalIgnoreCase))
            {
                result.Add(value);
            }
        }

        return result;
    }

    private static bool IsGenericSupportWord(string value)
    {
        string key = NormalizeKey(value);
        return key is "links" or "support" or "supports" or "support gems" or "support gem";
    }

    private static IEnumerable<string> SplitNames(string text)
    {
        string normalized = text.Replace("\r", " ", StringComparison.Ordinal)
            .Replace("\n", ",", StringComparison.Ordinal);
        foreach (string raw in normalized.Split([',', ';'], StringSplitOptions.RemoveEmptyEntries))
        {
            yield return raw;
        }
    }

    private static IReadOnlyDictionary<string, SkillView> BuildSkillMap(IReadOnlyList<SkillView> skills)
    {
        var result = new Dictionary<string, SkillView>(StringComparer.Ordinal);
        foreach (SkillView skill in skills)
        {
            string key = NormalizeKey(skill.Name);
            if (key.Length > 0 && !result.ContainsKey(key))
            {
                result[key] = skill;
            }
        }

        return result;
    }

    private static IReadOnlySet<string> BuildNodeSet(BuildComparisonInput input)
    {
        var result = new HashSet<string>(StringComparer.Ordinal);
        foreach (PassiveNodeView node in input.Keystones
                     .Concat(input.Notables)
                     .Concat(input.Ascendancy))
        {
            string key = NormalizeKey(node.Name);
            if (key.Length > 0)
            {
                result.Add(key);
            }
        }

        return result;
    }

    private static bool IsDeviationCovered(
        IReadOnlyList<BuildDeviationView> deviations,
        string target,
        string token)
    {
        string targetKey = NormalizeKey(target);
        string tokenKey = NormalizeKey(token);
        foreach (BuildDeviationView deviation in deviations)
        {
            string reasonKey = NormalizeKey(deviation.Reason);
            string deviationTargetKey = NormalizeKey(deviation.Target);
            if (tokenKey.Length > 0)
            {
                bool appliesToSkill = targetKey.Length > 0
                    && string.Equals(deviationTargetKey, targetKey, StringComparison.Ordinal);
                if (!appliesToSkill)
                {
                    appliesToSkill = deviationTargetKey.Length == 0
                        && targetKey.Length > 0
                        && reasonKey.Contains(targetKey, StringComparison.Ordinal);
                }

                if (appliesToSkill && reasonKey.Contains(tokenKey, StringComparison.Ordinal))
                {
                    return true;
                }

                continue;
            }

            if (targetKey.Length > 0
                && (string.Equals(deviationTargetKey, targetKey, StringComparison.Ordinal)
                    || deviationTargetKey.Length == 0 && reasonKey.Contains(targetKey, StringComparison.Ordinal)))
            {
                return true;
            }
        }

        return false;
    }

    private static bool IsSkillSection(string title)
    {
        string key = NormalizeKey(title);
        return key.Contains("skill", StringComparison.Ordinal)
            || key.Contains("link", StringComparison.Ordinal)
            || key.Contains("gem", StringComparison.Ordinal);
    }

    private static bool IsPassiveSection(string title)
    {
        string key = NormalizeKey(title);
        return key.Contains("keystone", StringComparison.Ordinal)
            || key.Contains("passive", StringComparison.Ordinal)
            || key.Contains("notable", StringComparison.Ordinal)
            || key.Contains("ascendanc", StringComparison.Ordinal)
            || key.Contains("tree", StringComparison.Ordinal);
    }

    private static bool StageHasContent(BuildStage stage)
    {
        return stage.Sections.Any(section => section.Bullets.Count > 0 || section.Paragraphs.Count > 0);
    }

    private static string Clean(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return "";
        }

        return string.Join(
            ' ',
            value.Replace("**", "", StringComparison.Ordinal)
                .Replace("__", "", StringComparison.Ordinal)
                .Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries))
            .Trim(' ', ':', '-', '\u00b7');
    }

    private static string NormalizeKey(string? value)
    {
        return Clean(value).ToLowerInvariant();
    }
}

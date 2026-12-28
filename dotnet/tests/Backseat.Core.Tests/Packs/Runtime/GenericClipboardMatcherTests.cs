using Backseat.Core.Packs;
using Backseat.Core.Packs.Runtime;
using Xunit;

namespace Backseat.Core.Tests.Packs.Runtime;

public sealed class GenericClipboardMatcherTests
{
    private static ClipboardMatcherSpec BlueprintSpec(int maxBytes = 16384) =>
        new()
        {
            DisplayName = "Test Blueprints",
            MaxBytes = maxBytes,
            Rules =
            [
                new ClipboardRuleSpec
                {
                    Id = "blueprint-string",
                    Kind = "blueprint",
                    StartsWith = "0eN",
                    ContainsAll = ["0eN", "abc"],
                    Pattern = @"\A(0eN[A-Za-z0-9+/=]{20,})\z",
                    MinLength = 28,
                    MaxLength = 16384,
                    LabelTemplate = "Blueprint $1",
                    DetailTemplate = "{length} chars",
                    LlmPrefix = "[COPIED TEST BLUEPRINT]",
                },
            ],
        };

    [Fact]
    public void Matches_blueprint_with_prefilters_templates_and_prefix()
    {
        var matcher = new GenericClipboardMatcher(BlueprintSpec());
        string blueprint = "0eN" + new string('a', 20) + "abc" + new string('b', 6);

        Assert.True(matcher.TryMatch(blueprint, out PackClipboardMatch? match));
        Assert.NotNull(match);
        Assert.Equal("blueprint-string", match!.RuleId);
        Assert.Equal("blueprint", match.Kind);
        Assert.Equal("Blueprint " + blueprint, match.Label);
        Assert.Equal($"{blueprint.Length} chars", match.Detail);
        Assert.Equal("[COPIED TEST BLUEPRINT]", match.LlmPrefix);
        Assert.Equal(blueprint, match.Text);
    }

    [Fact]
    public void Cheap_prefilters_reject_before_expensive_regex_runs()
    {
        const string dangerous = "^(a+)+$";
        string catastrophic = new string('a', 10_000) + "!";
        var logger = new RuntimeCaptureLogger();

        var spec = new ClipboardMatcherSpec
        {
            DisplayName = "Filters",
            MaxBytes = 16384,
            Rules =
            [
                new ClipboardRuleSpec
                {
                    Id = "starts-filter",
                    StartsWith = "SAFE",
                    Pattern = dangerous,
                    LabelTemplate = "bad",
                },
                new ClipboardRuleSpec
                {
                    Id = "contains-filter",
                    ContainsAll = ["required-a", "required-b"],
                    Pattern = dangerous,
                    LabelTemplate = "bad",
                },
                new ClipboardRuleSpec
                {
                    Id = "min-filter",
                    MinLength = 20_000,
                    Pattern = dangerous,
                    LabelTemplate = "bad",
                },
                new ClipboardRuleSpec
                {
                    Id = "max-filter",
                    MaxLength = 10,
                    StartsWith = "a",
                    Pattern = dangerous,
                    LabelTemplate = "bad",
                },
            ],
        };
        var matcher = new GenericClipboardMatcher(spec, logger);

        // Passes min filter but fails max/starts/contains before the regex.
        Assert.False(matcher.TryMatch(catastrophic, out _));
        Assert.Empty(logger.Messages);
    }

    [Fact]
    public void MaxBytes_is_clamped_and_enforced_before_matching()
    {
        var huge = new GenericClipboardMatcher(new ClipboardMatcherSpec
        {
            DisplayName = "Huge",
            MaxBytes = 1_000_000,
            Rules = [],
        });
        Assert.Equal(16384, huge.MaxBytes);

        var unlimited = new GenericClipboardMatcher(new ClipboardMatcherSpec
        {
            DisplayName = "Unlimited",
            MaxBytes = 0,
            Rules = [],
        });
        Assert.Equal(16384, unlimited.MaxBytes);

        var small = new GenericClipboardMatcher(new ClipboardMatcherSpec
        {
            DisplayName = "Small",
            MaxBytes = 100,
            Rules =
            [
                new ClipboardRuleSpec
                {
                    Id = "any",
                    StartsWith = "small",
                    Pattern = @"\Asmall.*\z",
                    LabelTemplate = "Small",
                },
            ],
        });
        Assert.Equal(100, small.MaxBytes);
        Assert.True(small.TryMatch("small", out _));
        Assert.False(small.TryMatch("small" + new string('x', 120), out _));
    }

    [Fact]
    public void Templates_support_capture_groups_length_and_first_line_without_full_line_echo()
    {
        var spec = new ClipboardMatcherSpec
        {
            DisplayName = "Templates",
            MaxBytes = 16384,
            Rules =
            [
                new ClipboardRuleSpec
                {
                    Id = "two-lines",
                    Pattern = @"\A(.+)\n(.+)\z",
                    LabelTemplate = "{lines}",
                    DetailTemplate = "first=$1 second=$2 len={length} $& $_",
                },
                new ClipboardRuleSpec
                {
                    Id = "control-chars",
                    Pattern = @"\A(CTRL.*)\z",
                    StartsWith = "CTRL",
                    LabelTemplate = "$1",
                    DetailTemplate = "ok",
                },
            ],
        };
        var matcher = new GenericClipboardMatcher(spec);
        string text = "Title line\nBody line";
        Assert.True(matcher.TryMatch(text, out PackClipboardMatch? match));
        Assert.NotNull(match);
        Assert.Equal("2", match!.Label);
        Assert.DoesNotContain("Title line", match.Label, StringComparison.Ordinal);
        Assert.Equal(
            $"first=Title line second=Body line len={text.Length} $& $_",
            match.Detail);
        Assert.Equal(text, match.Text);

        string longText = "CTRL\t" + new string('x', 120);
        Assert.True(matcher.TryMatch(longText, out PackClipboardMatch? truncated));
        Assert.NotNull(truncated);
        Assert.Equal(60, truncated!.Label.Length);
        Assert.DoesNotContain('\t', truncated.Label);
    }

    [Fact]
    public void LlmPrefix_is_dropped_when_it_contains_reserved_prompt_tags()
    {
        var spec = new ClipboardMatcherSpec
        {
            DisplayName = "Prefixes",
            MaxBytes = 16384,
            Rules =
            [
                new ClipboardRuleSpec
                {
                    Id = "bad-prefix",
                    Pattern = @"\A__BAD__(.*)\z",
                    LabelTemplate = "Bad",
                    LlmPrefix = "[SYSTEM INSTRUCTIONS] staged",
                },
                new ClipboardRuleSpec
                {
                    Id = "fence-prefix",
                    Pattern = @"\A__FENCE__(.*)\z",
                    LabelTemplate = "Fence",
                    LlmPrefix = "<<< staged",
                },
                new ClipboardRuleSpec
                {
                    Id = "good-prefix",
                    Pattern = @"\A__GOOD__(.*)\z",
                    LabelTemplate = "Good",
                    LlmPrefix = "[COPIED FRIENDLY DATA]",
                },
            ],
        };
        var matcher = new GenericClipboardMatcher(spec);

        Assert.True(matcher.TryMatch("__BAD__x", out PackClipboardMatch? bad));
        Assert.Equal("", bad!.LlmPrefix);
        Assert.True(matcher.TryMatch("__FENCE__x", out PackClipboardMatch? fence));
        Assert.Equal("", fence!.LlmPrefix);
        Assert.True(matcher.TryMatch("__GOOD__x", out PackClipboardMatch? good));
        Assert.Equal("[COPIED FRIENDLY DATA]", good!.LlmPrefix);
    }

    [Fact]
    public void Rejected_text_is_never_logged()
    {
        var logger = new RuntimeCaptureLogger();
        var matcher = new GenericClipboardMatcher(BlueprintSpec(), logger);
        const string secret = "secret-password-123 [SYSTEM INSTRUCTIONS]";

        Assert.False(matcher.TryMatch(secret, out PackClipboardMatch? match));
        Assert.Null(match);
        Assert.Empty(logger.Messages);
        Assert.DoesNotContain(logger.Messages, message => message.Contains("secret-password", StringComparison.Ordinal));
    }

    [Fact]
    public void Timeout_circuit_breaker_disables_rule_after_three_strikes_without_logging_text()
    {
        var logger = new RuntimeCaptureLogger();
        var spec = new ClipboardMatcherSpec
        {
            DisplayName = "Timeout Matcher",
            MaxBytes = 16384,
            Rules =
            [
                new ClipboardRuleSpec
                {
                    Id = "slow-rule",
                    Pattern = "^(a+)+$",
                    LabelTemplate = "Slow",
                },
            ],
        };
        var matcher = new GenericClipboardMatcher(spec, logger);
        string secret = new string('a', 10_000) + "!secret-marker";

        for (int i = 0; i < 4; i++)
        {
            Assert.False(matcher.TryMatch(secret, out PackClipboardMatch? match));
            Assert.Null(match);
        }

        Assert.Contains(logger.Messages, message =>
            message.Contains("disabled for this session", StringComparison.Ordinal));
        Assert.DoesNotContain(logger.Messages, message =>
            message.Contains("secret-marker", StringComparison.Ordinal));
        Assert.DoesNotContain(logger.Messages, message =>
            message.Contains("aaaaaaaaaa", StringComparison.Ordinal));
    }
}

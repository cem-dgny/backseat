using System.Text;
using Backseat.Core.Contracts;
using Backseat.Core.Events;
using Backseat.Core.Guides;
using Backseat.Core.Knowledge;
using Backseat.Core.Memory;
using Backseat.Core.Poe2;
using Backseat.Core.Poe2.Trade;
using Microsoft.Extensions.Logging;

namespace Backseat.Core.Orchestration;

public sealed partial class CopilotOrchestrator
{
    private readonly BuildStageMatcher _buildStageMatcher = new();
    private string? _lastInjectedBuildGuideBlock;

    internal sealed record Poe2TurnPromptContext(
        IReadOnlyList<string> Blocks,
        string? InjectedBuildGuideBlock = null,
        string? PreviousBuildGuideBlock = null)
    {
        public static readonly Poe2TurnPromptContext Empty = new([]);
    }

    internal Poe2TurnPromptContext BuildPoe2TurnPromptContext(
        GameProfile profile,
        string transcript,
        IReadOnlyList<string> clips)
    {
        if (!Poe2ProfileHelper.IsPoe2Profile(profile))
        {
            return Poe2TurnPromptContext.Empty;
        }

        var blocks = new List<string>();
        string? injectedBlock = null;
        string? previousBlock = null;
        string guideMarkdown = ReadPromptFileSafe(profile.PromptFile);
        if (guideMarkdown.Length > 0)
        {
            BuildGuidePromptContext.SplitBuildGuide guide = BuildGuidePromptContext.Split(guideMarkdown);
            if (guide.Stages.Count >= BuildGuidePromptContext.MinStagesForCompaction)
            {
                ClientLogState? live = _clientLog is not null && _cfg.Poe2.Enabled
                    ? ClientLogPoller.MapState(_clientLog.Poll(), _clientLog.Path)
                    : null;
                ActiveBuildStageInfo? activeStage = _buildStageMatcher.Match(guideMarkdown, live);
                BuildGuidePromptContext.ActiveStagePrompt activePrompt =
                    BuildGuidePromptContext.BuildActiveStagePrompt(guide, activeStage);
                if (activePrompt.Block is not null)
                {
                    lock (_sessionStateGate)
                    {
                        if (!string.Equals(
                                _lastInjectedBuildGuideBlock,
                                activePrompt.Block,
                                StringComparison.Ordinal))
                        {
                            previousBlock = _lastInjectedBuildGuideBlock;
                            _lastInjectedBuildGuideBlock = activePrompt.Block;
                            injectedBlock = activePrompt.Block;
                        }
                    }

                    if (injectedBlock is not null)
                    {
                        blocks.Add(injectedBlock);
                    }
                }

                string? requested = BuildGuidePromptContext.BuildRequestedStagesBlock(
                    guide,
                    transcript,
                    activePrompt.ActiveIndex,
                    activePrompt.NextIndex);
                if (!string.IsNullOrEmpty(requested))
                {
                    blocks.Add(requested);
                }
            }
        }

        if (clips.Count > 0)
        {
            string itemBlock = Poe2ItemPromptContext.Build(clips, ReadEquippedGearSlots(profile));
            if (itemBlock.Length > 0)
            {
                blocks.Add(itemBlock);
            }
        }

        return new Poe2TurnPromptContext(blocks, injectedBlock, previousBlock);
    }

    internal void RollbackBuildGuidePromptInjection(Poe2TurnPromptContext context)
    {
        if (context.InjectedBuildGuideBlock is null)
        {
            return;
        }

        lock (_sessionStateGate)
        {
            if (string.Equals(
                    _lastInjectedBuildGuideBlock,
                    context.InjectedBuildGuideBlock,
                    StringComparison.Ordinal))
            {
                _lastInjectedBuildGuideBlock = context.PreviousBuildGuideBlock;
            }
        }
    }

    private string ReadPromptFileSafe(string? path)
    {
        if (string.IsNullOrWhiteSpace(path))
        {
            return "";
        }

        try
        {
            return File.ReadAllText(path).Trim();
        }
        catch (Exception ex) when (
            ex is IOException
                or UnauthorizedAccessException
                or NotSupportedException
                or ArgumentException
                or System.Security.SecurityException)
        {
            _logger.LogDebug(ex, "Could not read build guide prompt file for stage context");
            return "";
        }
    }

    private IReadOnlyList<GearSlotInfo> ReadEquippedGearSlots(GameProfile profile)
    {
        if (_memory is not null)
        {
            try
            {
                IReadOnlyList<GearSlotInfo> memorySlots = _memory.GearSlots(profile.Key);
                if (memorySlots.Count > 0)
                {
                    return memorySlots;
                }
            }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                _logger.LogWarning(
                    ex,
                    "Failed to read equipped gear slots for profile '{Key}'",
                    profile.Key);
            }
        }

        lock (_gearLockGate)
        {
            try
            {
                return ResolveActiveGearLocker(profile)?.ListSlotDetails() ?? [];
            }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                _logger.LogWarning(ex, "Failed to read gear locker slots for equipped comparison");
                return [];
            }
        }
    }

    private async Task<(WikiKnowledgeCardInfo? Card, string? PromptBlock)> TryLookupWikiKnowledgeAsync(
        string userText,
        CancellationToken token)
    {
        IGameKnowledgeTool? tool = _gameKnowledgeTool;
        if (tool is null || !_cfg.Poe2.Enabled || !_cfg.Poe2.WikiLookupEnabled)
        {
            return (null, null);
        }

        try
        {
            if (!tool.CanAnswer(userText, out _, out _))
            {
                return (null, null);
            }

            bool includeIcon = _cfg.Poe2.WikiCacheIcons;
            GameKnowledgeResult result = await tool
                .TryLookupFromQuestionAsync(userText, includeIcon: includeIcon, token)
                .ConfigureAwait(false);
            if (!result.Found || result.Entry is null)
            {
                return (null, null);
            }

            GameKnowledgeEntry entry = result.Entry;
            WikiKnowledgeCardInfo? card = SnapshotBuilder.TrySanitizeWikiKnowledge(
                new WikiKnowledgeCardInfo
                {
                    Title = entry.Title,
                    KindLabel = MapKnowledgeKindLabel(entry.Kind),
                    Summary = entry.Summary,
                    KeyFacts = entry.KeyFacts ?? [],
                    SourceUri = entry.SourceUri?.AbsoluteUri ?? string.Empty,
                    CachedIconPath = includeIcon ? (entry.CachedIconPath ?? string.Empty) : string.Empty,
                    FromCache = result.FromCache || entry.FromCache,
                },
                _wikiIconCacheRoot);
            if (card is null)
            {
                return (null, null);
            }

            string? promptBlock = SanitizeWikiPromptBlock(result.PromptBlock);
            return (card, promptBlock);
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            _logger.LogWarning(ex, "PoE2 wiki knowledge lookup failed; continuing turn without wiki grounding");
            return (null, null);
        }
    }

    private static string MapKnowledgeKindLabel(GameKnowledgeKind kind) => kind switch
    {
        GameKnowledgeKind.Item => "Item",
        GameKnowledgeKind.SkillGem => "Skill Gem",
        GameKnowledgeKind.Boss => "Boss",
        GameKnowledgeKind.Mechanic => "Mechanic",
        _ => "Wiki",
    };

    private static string? SanitizeWikiPromptBlock(string? rawBlock)
    {
        if (string.IsNullOrWhiteSpace(rawBlock))
        {
            return null;
        }

        string trimmed = rawBlock.Trim();
        int bodyBudget = Poe2WikiKnowledgeTool.MaxPromptBlockChars
            - Poe2WikiKnowledgeTool.PromptBlockOpening.Length
            - Poe2WikiKnowledgeTool.PromptBlockClosing.Length
            - 2;
        if (bodyBudget < 1)
        {
            return null;
        }

        string body = trimmed;
        if (body.StartsWith(Poe2WikiKnowledgeTool.PromptBlockOpening, StringComparison.OrdinalIgnoreCase))
        {
            body = body[Poe2WikiKnowledgeTool.PromptBlockOpening.Length..];
        }

        if (body.EndsWith(Poe2WikiKnowledgeTool.PromptBlockClosing, StringComparison.OrdinalIgnoreCase))
        {
            body = body[..^Poe2WikiKnowledgeTool.PromptBlockClosing.Length];
        }

        string safeBody = MemoryDefenseFilter.Shared.SanitizeForPromptBlock(body, bodyBudget);
        if (string.IsNullOrWhiteSpace(safeBody))
        {
            return null;
        }

        if (safeBody.Length > bodyBudget)
        {
            safeBody = Poe2WikiTextSanitizer.TruncateRunes(safeBody, bodyBudget).TrimEnd();
        }

        return string.Concat(
            Poe2WikiKnowledgeTool.PromptBlockOpening,
            "\n",
            safeBody,
            "\n",
            Poe2WikiKnowledgeTool.PromptBlockClosing);
    }

    private Trade2SearchOffer? TryBuildTrade2SearchOffer(string userText)
    {
        try
        {
            if (!_tradeQueryParser.LooksLikeTradeSearchRequest(userText))
            {
                return null;
            }

            string activeLeague = _cfg.Poe2.TradeLeague;
            Poe2TradeLinkResult result = _tradeLinkBuilder.BuildFromNaturalLanguage(userText, activeLeague);
            if (!result.Success
                || result.SearchUri is null
                || !Poe2TradeLinkBuilder.IsAllowedTrade2Uri(result.SearchUri))
            {
                return null;
            }

            string resolvedLeague = result.Spec?.League ?? activeLeague;
            return SnapshotBuilder.TrySanitizeTrade2Search(new Trade2SearchOffer
            {
                Uri = result.SearchUri.OriginalString,
                League = resolvedLeague,
                Summary = result.Summary ?? string.Empty,
                SummaryPills = result.Spec?.SummaryPills is { Count: > 0 } pills ? [.. pills] : [],
                Warnings = result.Warnings is { Count: > 0 } warnings ? [.. warnings] : [],
            });
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            _logger.LogWarning(ex, "Failed to build PoE2 Trade2 search offer");
            return null;
        }
    }

    private static string BuildTrade2SearchPromptNote(Trade2SearchOffer offer)
    {
        string league = SanitizePromptNoteField(offer.League, 64);
        var safePills = new List<string>(offer.SummaryPills.Count);
        foreach (string rawPill in offer.SummaryPills)
        {
            string safePill = SanitizePromptNoteField(rawPill, 64);
            if (safePill.Length > 0)
            {
                safePills.Add(safePill);
            }
        }

        string filters = safePills.Count > 0
            ? string.Join(", ", safePills)
            : SanitizePromptNoteField(offer.Summary, 160);
        var builder = new StringBuilder();
        builder.AppendLine("[TRADE2 SEARCH READY]");
        if (league.Length > 0)
        {
            builder.Append("A pre-filtered PoE2 Trade2 search button is already attached for the player in league \"");
            builder.Append(league);
            builder.AppendLine("\".");
        }
        else
        {
            builder.AppendLine("A pre-filtered PoE2 Trade2 search button is already attached for the player.");
        }

        if (filters.Length > 0)
        {
            builder.Append("Active filters: ");
            builder.Append(filters);
            builder.AppendLine(".");
        }

        builder.AppendLine("Answer naturally and concisely without inventing or reading out any raw URL.");
        builder.Append("[/TRADE2 SEARCH READY]");
        return builder.ToString();
    }

    private static string SanitizePromptNoteField(string? text, int maxChars)
    {
        if (string.IsNullOrWhiteSpace(text) || maxChars < 1)
        {
            return string.Empty;
        }

        MemoryDefenseResult fact = MemoryDefenseFilter.Shared.SanitizeFact(text);
        if (!fact.Accepted || fact.WasRedacted)
        {
            return string.Empty;
        }

        string blockSafe = MemoryDefenseFilter.Shared.SanitizeForPromptBlock(fact.SanitizedText, maxChars);
        if (string.IsNullOrWhiteSpace(blockSafe))
        {
            return string.Empty;
        }

        var builder = new StringBuilder(Math.Min(blockSafe.Length, maxChars));
        foreach (Rune rune in blockSafe.EnumerateRunes())
        {
            int value = rune.Value;
            if (value is '\r' or '\n' or '\t')
            {
                if (builder.Length > 0 && builder[^1] != ' ')
                {
                    builder.Append(' ');
                }

                continue;
            }

            if (value is < 0x20 or 0x2014 or '[' or ']' or 0xFFFD)
            {
                continue;
            }

            if (builder.Length + rune.Utf16SequenceLength > maxChars)
            {
                break;
            }

            builder.Append(rune.ToString());
        }

        return builder.ToString().Trim();
    }
}

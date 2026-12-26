using System.Reflection;
using System.Text;
using Backseat.Core.Contracts;
using Backseat.Core.Storage;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace Backseat.Core.Memory;

public sealed record SoulDocument(
    string Path,
    string Content,
    long LastWriteTicks,
    long SizeBytes,
    bool Exists,
    bool IsDefault);

/// <summary>
/// Owner-controlled global SOUL.md storage. Seeds from the embedded canonical
/// template exactly once and never overwrites an existing file on seed.
/// </summary>
public sealed class SoulStore
{
    public const string FileName = "SOUL.md";
    public const int MaxBytes = 16 * 1024;
    public const int MaxUndoRevisions = 20;
    public const int MaxCustomInstructionChars = 240;
    public const int MaxCustomInstructionsTotalChars = 2000;

    private const int MaxReasonChars = 120;
    private const string ResourceName = "Backseat.Core.Resources.Soul.SOUL.md";
    private const string ProtectedNeverSection = "Never";
    private const string ProtectedHonestySection = "Honesty & Accuracy";

    private static readonly UTF8Encoding StrictUtf8 =
        new(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true);

    private readonly object _lock = new();
    private readonly IAtomicFileStore _fileStore;
    private readonly ILogger _logger;
    private readonly List<SoulRevision> _undoRevisions = [];
    private SoulDocument? _lastDocument;
    private (long MtimeTicks, long Size)? _lastStat;
    private int _currentRevision;

    public SoulStore(
        string soulPath,
        IAtomicFileStore? fileStore = null,
        ILogger? logger = null)
    {
        if (string.IsNullOrWhiteSpace(soulPath))
        {
            throw new ArgumentException("Soul path is required.", nameof(soulPath));
        }

        SoulPath = Path.GetFullPath(soulPath);
        _fileStore = fileStore ?? new AtomicFileStore();
        _logger = logger ?? NullLogger.Instance;
    }

    public string SoulPath { get; }

    public event Action<SoulDocument>? SoulChanged;

    public event Action<SoulUpdateEvent>? SoulUpdated;

    public int CurrentRevision
    {
        get
        {
            lock (_lock)
            {
                return _currentRevision;
            }
        }
    }

    public static string LoadDefaultTemplate()
    {
        Assembly assembly = typeof(SoulStore).Assembly;
        using Stream? stream = assembly.GetManifestResourceStream(ResourceName)
            ?? FindResource(assembly);
        if (stream is null)
        {
            throw new InvalidOperationException(
                $"Embedded resource '{ResourceName}' was not found.");
        }

        using var reader = new StreamReader(stream, new UTF8Encoding(false));
        string raw = reader.ReadToEnd();
        if (raw.Length > 0 && raw[0] == '\uFEFF')
        {
            raw = raw[1..];
        }

        return raw.Replace("\r\n", "\n", StringComparison.Ordinal)
            .Replace('\r', '\n');
    }

    public bool EnsureSeeded()
    {
        lock (_lock)
        {
            if (File.Exists(SoulPath))
            {
                return false;
            }

            string template = LoadDefaultTemplate();
            try
            {
                _fileStore.WriteText(SoulPath, template);
            }
            catch (Exception ex) when (IsFileAccessException(ex))
            {
                throw new MemoryOpError(
                    MemoryErrorCodes.IoError,
                    $"Could not seed {FileName}: {ex.Message}");
            }

            _lastDocument = BuildDocument(template, exists: true);
            _lastStat = FileStat();
            return true;
        }
    }

    public SoulDocument Read()
    {
        lock (_lock)
        {
            return ReadCore();
        }
    }

    public SoulStyleState ReadStyleState()
    {
        lock (_lock)
        {
            return SoulStyleCodec.Parse(ReadCore().Content);
        }
    }

    public SoulDocument Save(string content)
    {
        ArgumentNullException.ThrowIfNull(content);
        SoulDocument document;
        bool changed;
        lock (_lock)
        {
            document = WriteContentLocked(content, out changed);
        }

        if (changed)
        {
            SoulChanged?.Invoke(document);
        }

        return document;
    }

    public SoulDocument ResetToDefault()
    {
        return Save(LoadDefaultTemplate());
    }

    public SoulDocument? RefreshIfChanged()
    {
        SoulDocument? changedDocument;
        lock (_lock)
        {
            if (_lastDocument is null)
            {
                ReadCore();
                return null;
            }

            (long MtimeTicks, long Size)? currentStat = FileStat();
            if (currentStat == _lastStat)
            {
                return null;
            }

            SoulDocument previous = _lastDocument;
            SoulDocument document = ReadCore();
            bool changed = previous.Exists != document.Exists
                || !string.Equals(previous.Content, document.Content, StringComparison.Ordinal);
            if (!changed)
            {
                return null;
            }

            changedDocument = document;
        }

        SoulChanged?.Invoke(changedDocument);
        return changedDocument;
    }

    public SoulUpdateResult ApplyStructuredUpdate(
        SoulUpdateRequest request,
        MemoryOrigin origin = MemoryOrigin.Agent,
        string? turnId = null)
    {
        ArgumentNullException.ThrowIfNull(request);
        PreparedSoulRequest prepared = PrepareRequest(request);

        SoulUpdateResult result;
        SoulDocument? documentToNotify = null;
        SoulUpdateEvent? updateEvent = null;
        lock (_lock)
        {
            SoulDocument existingDocument = ReadCore();
            string existingContent = existingDocument.Content;
            SoulStyleState current = SoulStyleCodec.Parse(existingContent);

            var autoSummary = new List<string>();

            SoulTone nextTone = current.Tone;
            if (prepared.Tone.HasValue)
            {
                nextTone = prepared.Tone.Value;
                if (nextTone != current.Tone)
                {
                    autoSummary.Add($"Tone -> {ToneLabel(nextTone)}");
                }
            }

            SoulReplyLength nextLength = current.ReplyLength;
            if (prepared.ReplyLength.HasValue)
            {
                nextLength = prepared.ReplyLength.Value;
                if (nextLength != current.ReplyLength)
                {
                    autoSummary.Add($"Reply length -> {ReplyLengthLabel(nextLength)}");
                }
            }

            SoulSpoilerGuard nextGuard = current.SpoilerGuard;
            if (prepared.SpoilerGuard.HasValue)
            {
                nextGuard = prepared.SpoilerGuard.Value;
                if (nextGuard != current.SpoilerGuard)
                {
                    autoSummary.Add($"Spoiler guard -> {SpoilerGuardLabel(nextGuard)}");
                }
            }

            var nextFocus = new List<string>(current.FocusAreas);
            foreach (string area in prepared.RemoveFocusAreas)
            {
                int removed = nextFocus.RemoveAll(
                    existing => string.Equals(existing, area, StringComparison.OrdinalIgnoreCase));
                if (removed > 0)
                {
                    autoSummary.Add($"Removed focus: {area}");
                }
            }

            foreach (string area in prepared.AddFocusAreas)
            {
                if (!ContainsIgnoreCase(nextFocus, area))
                {
                    nextFocus.Add(area);
                    autoSummary.Add($"Added focus: {area}");
                }
            }

            string nextCustom = current.CustomInstructions;
            if (prepared.SetInstructions is not null)
            {
                nextCustom = prepared.SetInstructions;
                autoSummary.Add(nextCustom.Length == 0
                    ? "Cleared custom instructions"
                    : "Updated custom instructions");
            }
            else
            {
                if (prepared.RemoveInstruction is not null)
                {
                    List<string> lines = SplitCustomLines(nextCustom);
                    int matchIndex = FindInstructionMatchIndex(
                        lines,
                        prepared.RemoveInstruction,
                        out bool ambiguous);
                    if (ambiguous)
                    {
                        throw new MemoryOpError(
                            MemoryErrorCodes.ValidationError,
                            "remove_custom_instruction: matches multiple custom instructions; be more specific");
                    }

                    if (matchIndex < 0)
                    {
                        throw new MemoryOpError(
                            MemoryErrorCodes.ValidationError,
                            "remove_custom_instruction: no matching custom instruction found");
                    }

                    lines.RemoveAt(matchIndex);
                    nextCustom = JoinCustomLines(lines);
                    autoSummary.Add("Removed custom instruction");
                }

                if (prepared.AddInstruction is not null)
                {
                    List<string> lines = SplitCustomLines(nextCustom);
                    if (!ContainsInstruction(lines, prepared.AddInstruction))
                    {
                        lines.Add("- " + prepared.AddInstruction);
                        nextCustom = JoinCustomLines(lines);
                        autoSummary.Add("Added custom instruction");
                    }
                }

                if (Normalization.RuneLength(nextCustom.Trim()) > MaxCustomInstructionsTotalChars)
                {
                    throw new MemoryOpError(
                        MemoryErrorCodes.ValidationError,
                        $"custom_instructions must be at most {MaxCustomInstructionsTotalChars} characters");
                }
            }

            var nextState = new SoulStyleState(
                nextTone,
                nextLength,
                nextGuard,
                nextFocus,
                nextCustom);
            string nextMarkdown = SoulStyleCodec.Apply(existingContent, nextState);
            VerifyProtectedSections(existingContent, nextMarkdown);

            if (string.Equals(existingContent, nextMarkdown, StringComparison.Ordinal))
            {
                return new SoulUpdateResult(
                    0,
                    true,
                    "No changes",
                    current,
                    existingDocument,
                    null);
            }

            string summary = prepared.Reason ?? string.Join("; ", autoSummary);
            if (string.IsNullOrWhiteSpace(summary))
            {
                summary = "Updated Soul";
            }

            SoulDocument document = WriteContentLocked(nextMarkdown, out bool changed);
            int rev = ++_currentRevision;
            var change = new ChangeSummary
            {
                Kind = ChangeKind.Soul,
                Label = summary,
                Rev = rev,
                Origin = origin,
                Undoable = true,
                Undoes = null,
            };
            var revision = new SoulRevision(
                rev,
                existingContent,
                nextMarkdown,
                summary,
                origin,
                turnId,
                null,
                false,
                DateTimeOffset.UtcNow);
            PushRevisionLocked(revision);

            SoulStyleState storedState = SoulStyleCodec.Parse(nextMarkdown);
            result = new SoulUpdateResult(rev, false, summary, storedState, document, change);
            if (changed)
            {
                documentToNotify = document;
            }

            updateEvent = new SoulUpdateEvent(document, change, turnId);
        }

        if (documentToNotify is not null)
        {
            SoulChanged?.Invoke(documentToNotify);
        }

        if (updateEvent is not null)
        {
            SoulUpdated?.Invoke(updateEvent);
        }

        return result;
    }

    public SoulUpdateResult Undo(
        int? soulRev = null,
        MemoryOrigin origin = MemoryOrigin.Undo,
        string? turnId = null)
    {
        SoulUpdateResult result;
        SoulDocument? documentToNotify = null;
        SoulUpdateEvent? updateEvent = null;
        lock (_lock)
        {
            int index = FindUndoTargetLocked(soulRev);
            SoulRevision target = _undoRevisions[index];
            SoulDocument currentDocument = ReadCore();
            string currentContent = currentDocument.Content;
            if (!string.Equals(currentContent, target.NewContent, StringComparison.Ordinal))
            {
                throw new MemoryOpError(
                    MemoryErrorCodes.HistoryConflict,
                    "SOUL.md changed since that update. Edit in Settings -> Soul or undo the newest change first.",
                    "Undo the newest Soul change first, or edit the file directly in Settings -> Soul.");
            }

            SoulDocument restored = WriteContentLocked(target.PreviousContent, out bool changed);
            _undoRevisions[index] = target with { Undone = true };

            int rev = ++_currentRevision;
            string undoSummary = string.IsNullOrWhiteSpace(target.Summary)
                ? "Undid Soul change"
                : $"Undid: {target.Summary}";
            undoSummary = CapSummary(undoSummary);
            var change = new ChangeSummary
            {
                Kind = ChangeKind.Soul,
                Label = undoSummary,
                Rev = rev,
                Origin = origin,
                Undoable = false,
                Undoes = target.Rev,
            };
            var undoRevision = new SoulRevision(
                rev,
                currentContent,
                target.PreviousContent,
                undoSummary,
                origin,
                turnId,
                target.Rev,
                false,
                DateTimeOffset.UtcNow);
            PushRevisionLocked(undoRevision);

            SoulStyleState state = SoulStyleCodec.Parse(target.PreviousContent);
            result = new SoulUpdateResult(rev, false, undoSummary, state, restored, change);
            if (changed)
            {
                documentToNotify = restored;
            }

            updateEvent = new SoulUpdateEvent(restored, change, turnId);
        }

        if (documentToNotify is not null)
        {
            SoulChanged?.Invoke(documentToNotify);
        }

        if (updateEvent is not null)
        {
            SoulUpdated?.Invoke(updateEvent);
        }

        return result;
    }

    public IReadOnlyList<SoulRevision> History(int limit = 20)
    {
        if (limit <= 0)
        {
            return [];
        }

        lock (_lock)
        {
            int take = Math.Min(limit, _undoRevisions.Count);
            var entries = new List<SoulRevision>(take);
            for (int i = _undoRevisions.Count - 1; i >= 0 && entries.Count < take; i--)
            {
                entries.Add(_undoRevisions[i]);
            }

            return entries;
        }
    }

    private SoulDocument WriteContentLocked(string content, out bool changed)
    {
        ValidateContent(content);
        bool previousExists = TryReadExistingContent(out string previousContent);
        changed = !previousExists
            || !string.Equals(previousContent, content, StringComparison.Ordinal);
        try
        {
            _fileStore.WriteText(SoulPath, content);
        }
        catch (Exception ex) when (IsFileAccessException(ex))
        {
            throw new MemoryOpError(
                MemoryErrorCodes.IoError,
                $"Could not write {FileName}: {ex.Message}");
        }

        SoulDocument document = BuildDocument(content, exists: true);
        _lastDocument = document;
        _lastStat = (document.LastWriteTicks, document.SizeBytes);
        return document;
    }

    private void PushRevisionLocked(SoulRevision revision)
    {
        _undoRevisions.Add(revision);
        while (_undoRevisions.Count > MaxUndoRevisions)
        {
            _undoRevisions.RemoveAt(0);
        }
    }

    private int FindUndoTargetLocked(int? soulRev)
    {
        if (soulRev.HasValue)
        {
            for (int i = _undoRevisions.Count - 1; i >= 0; i--)
            {
                SoulRevision revision = _undoRevisions[i];
                if (revision.Rev != soulRev.Value)
                {
                    continue;
                }

                if (revision.Undoes.HasValue)
                {
                    throw new MemoryOpError(
                        MemoryErrorCodes.HistoryConflict,
                        "Only forward Soul changes can be undone.");
                }

                if (revision.Undone)
                {
                    throw new MemoryOpError(
                        MemoryErrorCodes.HistoryConflict,
                        "That Soul change was already undone.");
                }

                return i;
            }

            throw new MemoryOpError(
                MemoryErrorCodes.HistoryConflict,
                "Soul revision not found.");
        }

        for (int i = _undoRevisions.Count - 1; i >= 0; i--)
        {
            SoulRevision revision = _undoRevisions[i];
            if (revision.Undoes is null && !revision.Undone)
            {
                return i;
            }
        }

        throw new MemoryOpError(
            MemoryErrorCodes.HistoryConflict,
            "No Soul changes to undo.");
    }

    private static void VerifyProtectedSections(string existingContent, string nextMarkdown)
    {
        foreach (string section in new[] { ProtectedNeverSection, ProtectedHonestySection })
        {
            string before = SoulStyleCodec.ExtractSectionRaw(existingContent, section);
            string after = SoulStyleCodec.ExtractSectionRaw(nextMarkdown, section);
            if (!string.Equals(before, after, StringComparison.Ordinal))
            {
                throw new MemoryOpError(
                    MemoryErrorCodes.InternalError,
                    "Refused to modify protected Soul sections");
            }
        }
    }

    private static PreparedSoulRequest PrepareRequest(SoulUpdateRequest request)
    {
        SoulTone? tone = request.Tone is null ? null : ParseToneOption(request.Tone);
        SoulReplyLength? replyLength = request.ReplyLength is null
            ? null
            : ParseReplyLengthOption(request.ReplyLength);
        SoulSpoilerGuard? spoilerGuard = request.SpoilerGuard is null
            ? null
            : ParseSpoilerGuardOption(request.SpoilerGuard);

        IReadOnlyList<string> addFocus = NormalizeRequestedFocusAreas(
            request.AddFocusAreas,
            "add_focus_areas");
        IReadOnlyList<string> removeFocus = NormalizeRequestedFocusAreas(
            request.RemoveFocusAreas,
            "remove_focus_areas");

        bool hasMutatingField = tone.HasValue
            || replyLength.HasValue
            || spoilerGuard.HasValue
            || addFocus.Count > 0
            || removeFocus.Count > 0
            || request.AddCustomInstruction is not null
            || request.RemoveCustomInstruction is not null
            || request.SetCustomInstructions is not null;
        if (!hasMutatingField)
        {
            throw new MemoryOpError(
                MemoryErrorCodes.ValidationError,
                "Provide at least one Soul field to update.");
        }

        if (request.SetCustomInstructions is not null
            && (request.AddCustomInstruction is not null
                || request.RemoveCustomInstruction is not null))
        {
            throw new MemoryOpError(
                MemoryErrorCodes.ValidationError,
                "set_custom_instructions cannot be combined with add_custom_instruction or remove_custom_instruction");
        }

        string? addInstruction = request.AddCustomInstruction is null
            ? null
            : MemoryGuardrails.ValidateCustomInstructionText(
                request.AddCustomInstruction,
                "add_custom_instruction",
                MaxCustomInstructionChars);
        string? removeInstruction = request.RemoveCustomInstruction is null
            ? null
            : ValidateRemoveInstructionText(request.RemoveCustomInstruction);
        string? setInstructions = request.SetCustomInstructions is null
            ? null
            : MemoryGuardrails.ValidateCustomInstructionsText(
                request.SetCustomInstructions,
                "set_custom_instructions",
                MaxCustomInstructionsTotalChars);

        string? reason = null;
        if (request.Reason is not null)
        {
            string validatedReason = ValidateReason(request.Reason);
            reason = validatedReason.Length == 0 ? null : validatedReason;
        }

        return new PreparedSoulRequest(
            tone,
            replyLength,
            spoilerGuard,
            addFocus,
            removeFocus,
            addInstruction,
            removeInstruction,
            setInstructions,
            reason);
    }

    private static SoulTone ParseToneOption(string raw)
    {
        switch (raw.Trim().ToLowerInvariant())
        {
            case "calm_direct":
                return SoulTone.CalmDirect;
            case "hype_friendly":
                return SoulTone.HypeFriendly;
            case "dry_tactical":
                return SoulTone.DryTactical;
            default:
                throw new MemoryOpError(
                    MemoryErrorCodes.ValidationError,
                    "tone must be one of: calm_direct, hype_friendly, dry_tactical");
        }
    }

    private static SoulReplyLength ParseReplyLengthOption(string raw)
    {
        switch (raw.Trim().ToLowerInvariant())
        {
            case "short_voice":
                return SoulReplyLength.ShortVoice;
            case "balanced":
                return SoulReplyLength.Balanced;
            case "detailed":
                return SoulReplyLength.Detailed;
            default:
                throw new MemoryOpError(
                    MemoryErrorCodes.ValidationError,
                    "reply_length must be one of: short_voice, balanced, detailed");
        }
    }

    private static SoulSpoilerGuard ParseSpoilerGuardOption(string raw)
    {
        switch (raw.Trim().ToLowerInvariant())
        {
            case "no_spoilers":
                return SoulSpoilerGuard.NoSpoilers;
            case "light_hints":
                return SoulSpoilerGuard.LightHints;
            case "full_info":
                return SoulSpoilerGuard.FullInfo;
            default:
                throw new MemoryOpError(
                    MemoryErrorCodes.ValidationError,
                    "spoiler_guard must be one of: no_spoilers, light_hints, full_info");
        }
    }

    private static IReadOnlyList<string> NormalizeRequestedFocusAreas(
        IReadOnlyList<string>? areas,
        string fieldName)
    {
        var result = new List<string>();
        if (areas is null)
        {
            return result;
        }

        foreach (string area in areas)
        {
            if (area is null || string.IsNullOrWhiteSpace(area))
            {
                throw new MemoryOpError(
                    MemoryErrorCodes.ValidationError,
                    $"{fieldName}: focus area must be a non-empty string; allowed: Builds & Gear, Boss Mechanics, Economy & Crafting, Story & Quests");
            }

            string? canonical = CanonicalFocusArea(area.Trim());
            if (canonical is null)
            {
                throw new MemoryOpError(
                    MemoryErrorCodes.ValidationError,
                    $"{fieldName}: unknown focus area '{area.Trim()}'; allowed: Builds & Gear, Boss Mechanics, Economy & Crafting, Story & Quests");
            }

            if (!ContainsIgnoreCase(result, canonical))
            {
                result.Add(canonical);
            }
        }

        return result;
    }

    private static string? CanonicalFocusArea(string value)
    {
        foreach (string known in SoulStyleCodec.KnownFocusAreas)
        {
            if (string.Equals(known, value, StringComparison.OrdinalIgnoreCase))
            {
                return known;
            }
        }

        return value.Trim().ToLowerInvariant() switch
        {
            "builds_and_gear" => "Builds & Gear",
            "boss_mechanics" => "Boss Mechanics",
            "economy_and_crafting" => "Economy & Crafting",
            "story_and_quests" => "Story & Quests",
            _ => null,
        };
    }

    private static string ValidateRemoveInstructionText(string raw)
    {
        if (raw.Contains('\0', StringComparison.Ordinal))
        {
            throw new MemoryOpError(
                MemoryErrorCodes.ValidationError,
                "remove_custom_instruction: must not contain null bytes");
        }

        string normalized = raw.Replace("\r\n", "\n", StringComparison.Ordinal)
            .Replace('\r', '\n')
            .Trim();
        if (normalized.Length == 0)
        {
            throw new MemoryOpError(
                MemoryErrorCodes.ValidationError,
                "remove_custom_instruction: must not be empty");
        }

        if (NormalizeInstructionForCompare(normalized).Length == 0)
        {
            throw new MemoryOpError(
                MemoryErrorCodes.ValidationError,
                "remove_custom_instruction: must not be empty or only a bullet marker");
        }

        foreach (char ch in normalized)
        {
            if (ch is '\n' or '\r' || char.IsControl(ch))
            {
                throw new MemoryOpError(
                    MemoryErrorCodes.ValidationError,
                    "remove_custom_instruction: must be a single line without control characters");
            }
        }

        if (Normalization.RuneLength(normalized) > MaxCustomInstructionChars)
        {
            throw new MemoryOpError(
                MemoryErrorCodes.ValidationError,
                $"remove_custom_instruction: must be at most {MaxCustomInstructionChars} characters");
        }

        return normalized;
    }

    private static string ValidateReason(string raw)
    {
        if (raw.Contains('\0', StringComparison.Ordinal))
        {
            throw new MemoryOpError(
                MemoryErrorCodes.ValidationError,
                "reason must not contain null bytes");
        }

        if (raw.Contains('\u2014', StringComparison.Ordinal))
        {
            throw new MemoryOpError(
                MemoryErrorCodes.ValidationError,
                "reason must not contain em dashes");
        }

        string normalized = raw.Replace("\r\n", "\n", StringComparison.Ordinal)
            .Replace('\r', '\n');
        foreach (char ch in normalized)
        {
            if (char.IsControl(ch) && ch is not ('\n' or '\t'))
            {
                throw new MemoryOpError(
                    MemoryErrorCodes.ValidationError,
                    "reason must not contain control characters");
            }
        }

        string collapsed = string.Join(
            " ",
            normalized.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
        if (collapsed.Length == 0)
        {
            return "";
        }

        if (collapsed.Contains("<<<", StringComparison.Ordinal)
            || collapsed.Contains(">>>", StringComparison.Ordinal))
        {
            throw new MemoryOpError(
                MemoryErrorCodes.ValidationError,
                "reason must not contain fence delimiters");
        }

        if (collapsed.Contains("<!--", StringComparison.Ordinal)
            || collapsed.Contains("-->", StringComparison.Ordinal))
        {
            throw new MemoryOpError(
                MemoryErrorCodes.ValidationError,
                "reason must not contain HTML comment markers");
        }

        if (MemoryGuardrails.ContainsReservedPromptTag(collapsed))
        {
            throw new MemoryOpError(
                MemoryErrorCodes.ValidationError,
                "reason must not contain reserved Backseat prompt tags");
        }

        if (MemoryGuardrails.ContainsOverridePrefix(collapsed))
        {
            throw new MemoryOpError(
                MemoryErrorCodes.ValidationError,
                "reason must not look like a system override header");
        }

        if (MemoryGuardrails.ContainsSecret(collapsed))
        {
            throw new MemoryOpError(
                MemoryErrorCodes.ValidationError,
                "reason must not contain credentials or secrets");
        }

        if (Normalization.RuneLength(collapsed) > MaxReasonChars)
        {
            throw new MemoryOpError(
                MemoryErrorCodes.ValidationError,
                $"reason must be at most {MaxReasonChars} characters");
        }

        return collapsed;
    }

    private static List<string> SplitCustomLines(string custom)
    {
        var lines = new List<string>();
        if (string.IsNullOrEmpty(custom))
        {
            return lines;
        }

        string normalized = custom.Replace("\r\n", "\n", StringComparison.Ordinal)
            .Replace('\r', '\n');
        lines.AddRange(normalized.Split('\n'));
        return lines;
    }

    private static string JoinCustomLines(List<string> lines)
    {
        return string.Join("\n", lines).Trim();
    }

    private static string NormalizeInstructionForCompare(string line)
    {
        string trimmed = line.Trim();
        while (trimmed.Length > 0)
        {
            if (trimmed.StartsWith("- ", StringComparison.Ordinal)
                || trimmed.StartsWith("* ", StringComparison.Ordinal))
            {
                trimmed = trimmed[2..].TrimStart();
                continue;
            }

            if (trimmed is "-" or "*")
            {
                trimmed = "";
            }

            break;
        }

        return string.Join(
            " ",
            trimmed.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
    }

    private static bool ContainsInstruction(List<string> lines, string instruction)
    {
        string target = NormalizeInstructionForCompare(instruction);
        if (target.Length == 0)
        {
            return false;
        }

        foreach (string line in lines)
        {
            if (string.Equals(
                NormalizeInstructionForCompare(line),
                target,
                StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }

        return false;
    }

    private static int FindInstructionMatchIndex(
        List<string> lines,
        string instruction,
        out bool ambiguous)
    {
        ambiguous = false;
        string target = NormalizeInstructionForCompare(instruction);
        if (target.Length == 0)
        {
            return -1;
        }

        int exactIndex = -1;
        int exactCount = 0;
        for (int i = 0; i < lines.Count; i++)
        {
            if (string.Equals(
                NormalizeInstructionForCompare(lines[i]),
                target,
                StringComparison.OrdinalIgnoreCase))
            {
                exactCount++;
                exactIndex = i;
            }
        }

        if (exactCount == 1)
        {
            return exactIndex;
        }

        if (exactCount > 1)
        {
            ambiguous = true;
            return -1;
        }

        int substringIndex = -1;
        int substringCount = 0;
        for (int i = 0; i < lines.Count; i++)
        {
            string normalizedLine = NormalizeInstructionForCompare(lines[i]);
            if (normalizedLine.Contains(target, StringComparison.OrdinalIgnoreCase))
            {
                substringCount++;
                substringIndex = i;
            }
        }

        if (substringCount == 1)
        {
            return substringIndex;
        }

        if (substringCount > 1)
        {
            ambiguous = true;
        }

        return -1;
    }

    private static bool ContainsIgnoreCase(List<string> items, string value)
    {
        foreach (string item in items)
        {
            if (string.Equals(item, value, StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }

        return false;
    }

    private static string CapSummary(string summary)
    {
        if (string.IsNullOrEmpty(summary))
        {
            return summary;
        }

        return Normalization.RuneLength(summary) > MaxReasonChars
            ? Normalization.TakeRunes(summary, MaxReasonChars)
            : summary;
    }

    private static string ToneLabel(SoulTone tone) => tone switch
    {
        SoulTone.CalmDirect => "Calm & direct",
        SoulTone.HypeFriendly => "Hype & friendly",
        SoulTone.DryTactical => "Dry & tactical",
        _ => "Custom tone",
    };

    private static string ReplyLengthLabel(SoulReplyLength length) => length switch
    {
        SoulReplyLength.ShortVoice => "Short voice",
        SoulReplyLength.Balanced => "Balanced",
        SoulReplyLength.Detailed => "Detailed",
        _ => "Custom length",
    };

    private static string SpoilerGuardLabel(SoulSpoilerGuard guard) => guard switch
    {
        SoulSpoilerGuard.NoSpoilers => "No spoilers",
        SoulSpoilerGuard.LightHints => "Light hints",
        SoulSpoilerGuard.FullInfo => "Full info",
        _ => "Custom spoilers",
    };

    private bool TryReadExistingContent(out string content)
    {
        content = "";
        if (!File.Exists(SoulPath))
        {
            return false;
        }

        try
        {
            byte[] bytes = File.ReadAllBytes(SoulPath);
            content = StrictUtf8.GetString(bytes);
            if (content.Length > 0 && content[0] == '\uFEFF')
            {
                content = content[1..];
            }

            return true;
        }
        catch (Exception ex) when (IsFileAccessException(ex) || ex is DecoderFallbackException)
        {
            return false;
        }
    }

    private SoulDocument ReadCore()
    {
        if (!File.Exists(SoulPath))
        {
            string fallback = LoadDefaultTemplate();
            SoulDocument missing = BuildDocument(fallback, exists: false);
            _lastDocument = missing;
            _lastStat = null;
            return missing;
        }

        string content;
        try
        {
            byte[] bytes = File.ReadAllBytes(SoulPath);
            content = StrictUtf8.GetString(bytes);
            if (content.Length > 0 && content[0] == '\uFEFF')
            {
                content = content[1..];
            }
        }
        catch (Exception ex) when (IsFileAccessException(ex) || ex is DecoderFallbackException)
        {
            _logger.LogWarning("Could not read {FileName}: {Reason}", FileName, ex.Message);
            string fallback = LoadDefaultTemplate();
            SoulDocument unreadable = BuildDocument(fallback, exists: false);
            _lastDocument = unreadable;
            _lastStat = null;
            return unreadable;
        }

        SoulDocument document = BuildDocument(content, exists: true);
        _lastDocument = document;
        _lastStat = (document.LastWriteTicks, document.SizeBytes);
        return document;
    }

    private SoulDocument BuildDocument(string content, bool exists)
    {
        string template = LoadDefaultTemplate();
        (long MtimeTicks, long Size) stat = exists ? FileStat() ?? (0, 0) : (0, 0);
        long ticks = stat.MtimeTicks;
        long size = exists ? stat.Size : Encoding.UTF8.GetByteCount(content);
        return new SoulDocument(
            SoulPath,
            content,
            ticks,
            size,
            exists,
            string.Equals(content, template, StringComparison.Ordinal));
    }

    private (long MtimeTicks, long Size)? FileStat()
    {
        try
        {
            var info = new FileInfo(SoulPath);
            if (!info.Exists)
            {
                return null;
            }

            return (info.LastWriteTimeUtc.Ticks, info.Length);
        }
        catch (Exception ex) when (IsFileAccessException(ex))
        {
            return null;
        }
    }

    private static void ValidateContent(string content)
    {
        if (content.Contains('\0', StringComparison.Ordinal))
        {
            throw new MemoryOpError(
                MemoryErrorCodes.ValidationError,
                $"{FileName} must not contain null bytes");
        }

        if (content.Contains('\u2014', StringComparison.Ordinal))
        {
            throw new MemoryOpError(
                MemoryErrorCodes.ValidationError,
                $"{FileName} must not contain em dashes");
        }

        int bytes = Encoding.UTF8.GetByteCount(content);
        if (bytes > MaxBytes)
        {
            throw new MemoryOpError(
                MemoryErrorCodes.ValidationError,
                $"{FileName} must be at most {MaxBytes} bytes");
        }
    }

    private static Stream? FindResource(Assembly assembly)
    {
        foreach (string name in assembly.GetManifestResourceNames())
        {
            if (name.EndsWith(".SOUL.md", StringComparison.OrdinalIgnoreCase)
                && name.Contains(".Resources.Soul.", StringComparison.OrdinalIgnoreCase))
            {
                return assembly.GetManifestResourceStream(name);
            }
        }

        return null;
    }

    private static bool IsFileAccessException(Exception ex)
    {
        return ex is IOException
            or UnauthorizedAccessException
            or NotSupportedException
            or ArgumentException
            or System.Security.SecurityException;
    }

    private sealed record PreparedSoulRequest(
        SoulTone? Tone,
        SoulReplyLength? ReplyLength,
        SoulSpoilerGuard? SpoilerGuard,
        IReadOnlyList<string> AddFocusAreas,
        IReadOnlyList<string> RemoveFocusAreas,
        string? AddInstruction,
        string? RemoveInstruction,
        string? SetInstructions,
        string? Reason);
}

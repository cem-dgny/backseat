using Backseat.Core.Memory;

namespace Backseat.Core.Poe2;

public static class Pob2Limits
{
    public const int MaxXmlBytes = 10 * 1024 * 1024;

    public const int MaxShareCodeChars = 512 * 1024;

    public const int MaxDecompressedBytes = 10 * 1024 * 1024;

    public const int MaxPromptChars = 1800;

    public const int MaxNotesExcerptChars = 500;

    public const int MaxSkillsInPrompt = 6;

    public const int MaxModsPerItemInSnapshot = 8;
}

public sealed record Pob2BuildStats
{
    public double? Life { get; init; }

    public double? EnergyShield { get; init; }

    public double? Mana { get; init; }

    public double? Spirit { get; init; }

    public double? Armour { get; init; }

    public double? Evasion { get; init; }

    public double? BlockChance { get; init; }

    public double? FireResist { get; init; }

    public double? ColdResist { get; init; }

    public double? LightningResist { get; init; }

    public double? ChaosResist { get; init; }

    public double? CombinedDps { get; init; }

    public double? TotalDps { get; init; }

    public double? FullDps { get; init; }

    public double? Str { get; init; }

    public double? Dex { get; init; }

    public double? Int { get; init; }
}

public sealed record Pob2BuildInfo
{
    public int Level { get; init; }

    public string ClassName { get; init; } = "";

    public string AscendClassName { get; init; } = "";

    public int MainSocketGroup { get; init; } = 1;

    public string TargetVersion { get; init; } = "";

    public Pob2BuildStats Stats { get; init; } = new();
}

public sealed record Pob2GemInfo
{
    public string Name { get; init; } = "";

    public int Level { get; init; }

    public int Quality { get; init; }

    public bool Enabled { get; init; } = true;

    public bool IsSupport { get; init; }

    public int Count { get; init; } = 1;
}

public sealed record Pob2SkillGroup
{
    public int Index { get; init; }

    public string Slot { get; init; } = "";

    public string Label { get; init; } = "";

    public bool Enabled { get; init; } = true;

    public bool IncludeInFullDps { get; init; }

    public IReadOnlyList<Pob2GemInfo> ActiveGems { get; init; } = [];

    public IReadOnlyList<Pob2GemInfo> SupportGems { get; init; } = [];
}

public sealed record Pob2SkillsSection
{
    public int ActiveSkillSetId { get; init; } = 1;

    public string ActiveSkillSetTitle { get; init; } = "";

    public IReadOnlyList<Pob2SkillGroup> Groups { get; init; } = [];
}

public sealed record Pob2EquippedItem
{
    public string Slot { get; init; } = "";

    public int ItemId { get; init; }

    public string Rarity { get; init; } = "";

    public string Name { get; init; } = "";

    public string BaseType { get; init; } = "";

    public string ItemClass { get; init; } = "";

    public IReadOnlyList<string> KeyMods { get; init; } = [];

    public string RawText { get; init; } = "";
}

public sealed record Pob2ItemsSection
{
    public int ActiveItemSetId { get; init; } = 1;

    public string ActiveItemSetTitle { get; init; } = "";

    public bool UseSecondWeaponSet { get; init; }

    public IReadOnlyList<Pob2EquippedItem> Equipped { get; init; } = [];
}

public sealed record Pob2TreeSection
{
    public int ActiveSpecIndex { get; init; } = 1;

    public string ActiveSpecTitle { get; init; } = "";

    public string TreeVersion { get; init; } = "";

    public int ClassId { get; init; }

    public int AscendClassId { get; init; }

    public IReadOnlyList<int> AllocatedNodeIds { get; init; } = [];

    public int AllocatedNodeCount { get; init; }

    public int JewelSocketCount { get; init; }
}

public sealed record Pob2BuildSnapshot
{
    public int SchemaVersion { get; init; } = 1;

    public string ProfileKey { get; init; } = "";

    public string SourceKind { get; init; } = "xml_file";

    public string SourcePath { get; init; } = "";

    public string SourceLabel { get; init; } = "";

    public DateTimeOffset SyncedAtUtc { get; init; }

    public string ContentSha256 { get; init; } = "";

    public Pob2BuildInfo Build { get; init; } = new();

    public Pob2SkillsSection Skills { get; init; } = new();

    public Pob2ItemsSection Items { get; init; } = new();

    public Pob2TreeSection Tree { get; init; } = new();

    public string NotesExcerpt { get; init; } = "";

    public Pob2BuildSummary ToSummary()
    {
        int allocated = Tree.AllocatedNodeCount > 0
            ? Tree.AllocatedNodeCount
            : Tree.AllocatedNodeIds?.Count ?? 0;
        return new Pob2BuildSummary
        {
            ProfileKey = ProfileKey,
            SourceKind = SourceKind,
            SourcePath = SourcePath,
            SourceLabel = SourceLabel,
            SyncedAtUtc = SyncedAtUtc,
            Level = Build.Level,
            ClassName = Build.ClassName,
            AscendClassName = Build.AscendClassName,
            Stats = Build.Stats ?? new Pob2BuildStats(),
            ActiveSkillCount = Pob2ModelHelpers.CountEnabledSkillGroups(Skills),
            EquippedItemCount = Items.Equipped?.Count ?? 0,
            AllocatedNodeCount = allocated,
            TreeVersion = Tree.TreeVersion,
            ActiveSpecTitle = Tree.ActiveSpecTitle,
        };
    }
}

public sealed record Pob2BuildSummary
{
    public string ProfileKey { get; init; } = "";

    public string SourceKind { get; init; } = "";

    public string SourcePath { get; init; } = "";

    public string SourceLabel { get; init; } = "";

    public DateTimeOffset SyncedAtUtc { get; init; }

    public int Level { get; init; }

    public string ClassName { get; init; } = "";

    public string AscendClassName { get; init; } = "";

    public Pob2BuildStats Stats { get; init; } = new();

    public int ActiveSkillCount { get; init; }

    public int EquippedItemCount { get; init; }

    public int AllocatedNodeCount { get; init; }

    public string TreeVersion { get; init; } = "";

    public string ActiveSpecTitle { get; init; } = "";
}

public sealed record Pob2SyncResult
{
    public bool Succeeded { get; init; }

    public bool Unchanged { get; init; }

    public Pob2BuildSnapshot? Snapshot { get; init; }

    public string ErrorMessage { get; init; } = "";

    public Pob2SnapshotSyncResult? Reconciliation { get; init; }
}

public interface IPob2BuildService : IDisposable
{
    Pob2BuildSnapshot? GetSnapshot(string profileKey);

    Pob2BuildSummary? GetSummary(string profileKey);

    Task<Pob2SyncResult> ImportXmlFileAsync(string profileKey, string filePath, CancellationToken ct = default);

    Task<Pob2SyncResult> ImportShareCodeAsync(string profileKey, string shareCode, CancellationToken ct = default);

    Task<Pob2SyncResult> SyncFromConfiguredPathAsync(string profileKey, CancellationToken ct = default);

    Task ClearAsync(string profileKey, CancellationToken ct = default);

    string RenderPromptBlock(string profileKey, DateTimeOffset? nowUtc = null);

    string RenderPromptBlock(
        string profileKey,
        DateTimeOffset nowUtc,
        int? liveClientLevel) =>
        RenderPromptBlock(profileKey, nowUtc);

    void WatchConfiguredPath(string profileKey, string? filePath);

    event Action<string, Pob2BuildSnapshot?>? SnapshotChanged;
}

internal static class Pob2ModelHelpers
{
    public static int CountEnabledSkillGroups(Pob2SkillsSection? skills)
    {
        if (skills?.Groups is null)
        {
            return 0;
        }

        int count = 0;
        foreach (Pob2SkillGroup group in skills.Groups)
        {
            if (group is null || !group.Enabled || group.ActiveGems is null)
            {
                continue;
            }

            bool hasEnabledActive = false;
            foreach (Pob2GemInfo gem in group.ActiveGems)
            {
                if (gem is not null && gem.Enabled)
                {
                    hasEnabledActive = true;
                    break;
                }
            }

            if (hasEnabledActive)
            {
                count++;
            }
        }

        return count;
    }
}

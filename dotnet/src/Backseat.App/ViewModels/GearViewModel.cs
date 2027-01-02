using System.Collections.ObjectModel;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;
using System.Windows.Input;
using Backseat.App.Infrastructure;
using Backseat.Core.Contracts;
using Backseat.Core.Imaging;
using Backseat.Core.Poe2;

namespace Backseat.App.ViewModels;

public enum GearAutoCaptureStatusKind
{
    None,
    Updated,
    Ignored,
    Info,
}

public sealed class GearSlotItemViewModel : ObservableObject
{
    private bool _isRecentlyUpdated;
    private bool _isPinned;
    private bool _isHovered;

    public GearSlotItemViewModel(
        GearSlotInfo source,
        bool showGroupHeader,
        bool isRecentlyUpdated = false,
        bool isPlaceholder = false)
    {
        ArgumentNullException.ThrowIfNull(source);
        Slot = source.Slot;
        Group = string.Equals(source.Group, "flasks_charms", StringComparison.Ordinal)
            ? "flasks_charms"
            : "equipment";
        GroupLabel = Group == "flasks_charms" ? "Flasks and charms" : "Equipment";
        Occupied = source.Occupied;
        Name = source.Name ?? string.Empty;
        BaseType = source.BaseType ?? string.Empty;
        ItemClass = source.ItemClass ?? string.Empty;
        Rarity = source.Rarity ?? string.Empty;
        RawText = source.RawText ?? string.Empty;
        SummaryLines = source.SummaryLines ?? [];
        ShowGroupHeader = showGroupHeader;
        IsPlaceholder = isPlaceholder;
        _isRecentlyUpdated = isRecentlyUpdated;

        VisualKind = ComputeVisualKind(Slot, Occupied, Rarity);
        IconKey = ComputeIconKey(Slot);
        SetBadge = ComputeSetBadge(Slot);
        ShortSlotLabel = ComputeShortSlotLabel(Slot);
        ShortName = ComputeShortName(Slot, Occupied, Name);
        StatSummary = Occupied ? ComputeStatSummary(SummaryLines) : string.Empty;
        (ImplicitLine, ModLines) = SplitMods(SummaryLines);
    }

    public string Slot { get; }

    public string Group { get; }

    public string GroupLabel { get; }

    public bool ShowGroupHeader { get; }

    public bool IsPlaceholder { get; }

    public bool Occupied { get; }

    public string Name { get; }

    public string BaseType { get; }

    public string ItemClass { get; }

    public string Rarity { get; }

    public string RawText { get; }

    public IReadOnlyList<string> SummaryLines { get; }

    public string VisualKind { get; }

    public string IconKey { get; }

    public string SetBadge { get; }

    public bool HasSetBadge => SetBadge.Length > 0;

    public string ShortSlotLabel { get; }

    public string ShortName { get; }

    public string StatSummary { get; }

    public bool HasStatSummary => Occupied && StatSummary.Length > 0;

    public string ImplicitLine { get; }

    public bool HasImplicitLine => ImplicitLine.Length > 0;

    public IReadOnlyList<string> ModLines { get; }

    public string DisplayName => Occupied
        ? (string.IsNullOrWhiteSpace(Name) ? "Saved item" : Name)
        : "Empty";

    public string AutomationName => $"Slot: {Slot}, {(Occupied ? DisplayName : "Empty")}";

    public bool HasBaseType => Occupied && !string.IsNullOrWhiteSpace(BaseType);

    public string BaseTypeText => BaseType.Trim();

    public bool IsSwap => string.Equals(Slot, "Weapon Swap", StringComparison.Ordinal)
        || string.Equals(Slot, "Offhand Swap", StringComparison.Ordinal);

    public bool IsRecentlyUpdated
    {
        get => _isRecentlyUpdated;
        internal set => SetProperty(ref _isRecentlyUpdated, value);
    }

    public bool IsPinned
    {
        get => _isPinned;
        internal set => SetProperty(ref _isPinned, value);
    }

    public bool IsHovered
    {
        get => _isHovered;
        internal set => SetProperty(ref _isHovered, value);
    }

    private static string ComputeVisualKind(string slot, bool occupied, string rarity)
    {
        if (!occupied)
        {
            return "Empty";
        }

        if (string.Equals(slot, "Life Flask", StringComparison.OrdinalIgnoreCase))
        {
            return "LifeFlask";
        }

        if (string.Equals(slot, "Mana Flask", StringComparison.OrdinalIgnoreCase))
        {
            return "ManaFlask";
        }

        return rarity.Trim().ToLowerInvariant() switch
        {
            "unique" => "Unique",
            "rare" => "Rare",
            "magic" => "Magic",
            _ => "Normal",
        };
    }

    private static string ComputeIconKey(string slot)
    {
        return slot.Trim().ToLowerInvariant() switch
        {
            "weapon" or "weapon swap" => "IconSlotWeapon",
            "offhand" or "offhand swap" => "IconSlotOffhand",
            "helm" or "helmet" => "IconSlotHelmet",
            "body armour" or "body" => "IconSlotBody",
            "amulet" => "IconSlotAmulet",
            "ring 1" or "ring 2" or "ring" => "IconSlotRing",
            "gloves" => "IconSlotGloves",
            "boots" => "IconSlotBoots",
            "belt" => "IconSlotBelt",
            "life flask" or "mana flask" => "IconSlotFlask",
            "charm 1" or "charm 2" or "charm 3" or "charm" => "IconSlotCharm",
            _ => "IconGear",
        };
    }

    private static string ComputeSetBadge(string slot)
    {
        return slot switch
        {
            "Weapon" or "Offhand" => "I",
            "Weapon Swap" or "Offhand Swap" => "II",
            _ => string.Empty,
        };
    }

    private static string ComputeShortSlotLabel(string slot)
    {
        return slot switch
        {
            "Charm 1" => "C1",
            "Charm 2" => "C2",
            "Charm 3" => "C3",
            _ => slot,
        };
    }

    private static string ComputeShortName(string slot, bool occupied, string name)
    {
        if (!occupied)
        {
            return "Empty";
        }

        string trimmed = string.IsNullOrWhiteSpace(name) ? slot : name.Trim();
        if (slot.StartsWith("Charm", StringComparison.OrdinalIgnoreCase)
            && trimmed.EndsWith(" Charm", StringComparison.OrdinalIgnoreCase)
            && trimmed.Length > 6)
        {
            return trimmed[..^6].Trim();
        }

        return trimmed;
    }

    private static string ComputeStatSummary(IReadOnlyList<string> lines)
    {
        if (lines.Count == 0)
        {
            return string.Empty;
        }

        string? fallback = null;
        foreach (string rawLine in lines)
        {
            string line = rawLine.Trim();
            if (line.Length == 0
                || line.StartsWith("Quality:", StringComparison.OrdinalIgnoreCase)
                || line.StartsWith("Sockets:", StringComparison.OrdinalIgnoreCase)
                || line.StartsWith("Stack Size:", StringComparison.OrdinalIgnoreCase)
                || line.StartsWith("Charges:", StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            string compact = ShortenStatLine(line);
            if (line.Contains("to Level of all", StringComparison.OrdinalIgnoreCase)
                || line.Contains("Movement Speed", StringComparison.OrdinalIgnoreCase)
                || line.Contains("Attack Speed", StringComparison.OrdinalIgnoreCase)
                || line.Contains("Cast Speed", StringComparison.OrdinalIgnoreCase)
                || line.Contains("to maximum Life", StringComparison.OrdinalIgnoreCase)
                || line.Contains("to all Elemental Resistances", StringComparison.OrdinalIgnoreCase)
                || line.Contains("Resistance", StringComparison.OrdinalIgnoreCase)
                || line.Contains("to Spirit", StringComparison.OrdinalIgnoreCase)
                || line.Contains("Recovers ", StringComparison.OrdinalIgnoreCase)
                || line.Contains("Evasion Rating:", StringComparison.OrdinalIgnoreCase)
                || line.Contains("Armour:", StringComparison.OrdinalIgnoreCase)
                || line.Contains("Energy Shield:", StringComparison.OrdinalIgnoreCase))
            {
                return compact;
            }

            fallback ??= compact;
        }

        return fallback ?? ShortenStatLine(lines[0].Trim());
    }

    private static string ShortenStatLine(string line)
    {
        string result = line
            .Replace(" (implicit)", string.Empty, StringComparison.OrdinalIgnoreCase)
            .Replace("to maximum Life", "Life", StringComparison.OrdinalIgnoreCase)
            .Replace("to maximum Mana", "Mana", StringComparison.OrdinalIgnoreCase)
            .Replace("to all Elemental Resistances", "All Res", StringComparison.OrdinalIgnoreCase)
            .Replace("to Fire Resistance", "Fire Res", StringComparison.OrdinalIgnoreCase)
            .Replace("to Cold Resistance", "Cold Res", StringComparison.OrdinalIgnoreCase)
            .Replace("to Lightning Resistance", "Light Res", StringComparison.OrdinalIgnoreCase)
            .Replace("to Chaos Resistance", "Chaos Res", StringComparison.OrdinalIgnoreCase)
            .Replace("increased Movement Speed", "Move Spd", StringComparison.OrdinalIgnoreCase)
            .Replace("increased Attack Speed", "Atk Spd", StringComparison.OrdinalIgnoreCase)
            .Replace("increased Cast Speed", "Cast Spd", StringComparison.OrdinalIgnoreCase)
            .Replace("increased Critical Hit Chance", "Crit", StringComparison.OrdinalIgnoreCase)
            .Replace("to Level of all ", string.Empty, StringComparison.OrdinalIgnoreCase)
            .Replace("Spell Skills", "Spells", StringComparison.OrdinalIgnoreCase)
            .Replace("Projectile Skills", "Proj", StringComparison.OrdinalIgnoreCase)
            .Replace("Evasion Rating: ", "EV ", StringComparison.OrdinalIgnoreCase)
            .Replace("Energy Shield: ", "ES ", StringComparison.OrdinalIgnoreCase)
            .Replace("Armour: ", "AR ", StringComparison.OrdinalIgnoreCase)
            .Replace("to Spirit", "Spirit", StringComparison.OrdinalIgnoreCase);

        if (result.StartsWith("Recovers ", StringComparison.OrdinalIgnoreCase))
        {
            int overIdx = result.IndexOf(" over ", StringComparison.OrdinalIgnoreCase);
            if (overIdx > 9)
            {
                result = result[9..overIdx].Trim();
            }
        }

        return result.Length > 26 ? result[..25].TrimEnd() + "..." : result;
    }

    private static (string Implicit, IReadOnlyList<string> Mods) SplitMods(IReadOnlyList<string> lines)
    {
        if (lines.Count == 0)
        {
            return (string.Empty, []);
        }

        int implicitIdx = -1;
        for (int i = 0; i < lines.Count; i++)
        {
            if (lines[i].Contains("(implicit)", StringComparison.OrdinalIgnoreCase))
            {
                implicitIdx = i;
                break;
            }
        }

        if (implicitIdx < 0 && lines.Count > 1 && LooksLikeHeaderStat(lines[0]))
        {
            implicitIdx = 0;
        }

        if (implicitIdx < 0)
        {
            return (string.Empty, lines);
        }

        string imp = lines[implicitIdx]
            .Replace(" (implicit)", string.Empty, StringComparison.OrdinalIgnoreCase)
            .Trim();
        var mods = new List<string>(lines.Count - 1);
        for (int i = 0; i < lines.Count; i++)
        {
            if (i != implicitIdx)
            {
                mods.Add(lines[i]);
            }
        }

        return (imp, mods);
    }

    private static bool LooksLikeHeaderStat(string line)
    {
        return line.StartsWith("Evasion", StringComparison.OrdinalIgnoreCase)
            || line.StartsWith("Armour", StringComparison.OrdinalIgnoreCase)
            || line.StartsWith("Energy Shield", StringComparison.OrdinalIgnoreCase)
            || line.StartsWith("Physical Damage:", StringComparison.OrdinalIgnoreCase)
            || line.StartsWith("Critical Hit Chance:", StringComparison.OrdinalIgnoreCase)
            || line.StartsWith("Attacks per Second:", StringComparison.OrdinalIgnoreCase)
            || line.StartsWith("Recovers ", StringComparison.OrdinalIgnoreCase)
            || line.StartsWith("Used when", StringComparison.OrdinalIgnoreCase)
            || line.StartsWith("Sockets:", StringComparison.OrdinalIgnoreCase)
            || line.StartsWith("Quality:", StringComparison.OrdinalIgnoreCase);
    }
}

public sealed class GearGroupViewModel
{
    public GearGroupViewModel(string key, string label, IReadOnlyList<GearSlotItemViewModel> slots)
    {
        Key = key;
        Label = label;
        Slots = slots;
        Count = slots.Count;
        OccupiedCount = slots.Count(slot => slot.Occupied);
    }

    public string Key { get; }

    public string Label { get; }

    public IReadOnlyList<GearSlotItemViewModel> Slots { get; }

    public int Count { get; }

    public int OccupiedCount { get; }

    public string SummaryText => $"{OccupiedCount} of {Count}";
}

/// <summary>
/// Master-detail gear locker state, clipboard save, slot delete, and clear-all
/// confirmation for the Character view. Mirrors GearView.ts.
/// </summary>
public sealed class GearViewModel : ObservableObject, IDisposable
{
    public const int FallbackSlotCount = 17;
    public const double DefaultSelfCopyWindowSeconds = 2.0;
    public const string ToolbarHelperText = "Toggle Auto-equip to save items as you Ctrl+C in PoE2, or copy once and click Save from clipboard.";
    public const string ListeningLabelText = "Listening for Ctrl+C";
    public const string ListeningHintText = "Hover any equipped item in PoE2 and press Ctrl+C to update its slot";
    public const string IgnoredNonGearText = "Ignored non-gear item";
    public static readonly TimeSpan AutoCaptureHighlightDuration = TimeSpan.FromMilliseconds(1800);

    private static readonly string[] LongestFirstSlots = ItemParser.SlotOrder
        .OrderByDescending(static slot => slot.Length)
        .ToArray();

    private static readonly (string Key, string Group, string? Alias)[] PaperDollSlotSpecs =
    [
        ("Weapon", "equipment", null),
        ("Offhand", "equipment", null),
        ("Helm", "equipment", "Helmet"),
        ("Body Armour", "equipment", null),
        ("Amulet", "equipment", null),
        ("Ring 1", "equipment", null),
        ("Ring 2", "equipment", null),
        ("Gloves", "equipment", null),
        ("Belt", "equipment", null),
        ("Boots", "equipment", null),
        ("Life Flask", "flasks_charms", null),
        ("Mana Flask", "flasks_charms", null),
        ("Charm 1", "flasks_charms", null),
        ("Charm 2", "flasks_charms", null),
        ("Charm 3", "flasks_charms", null),
    ];

    private static readonly string[] CompactSlotOrder =
    [
        "Weapon",
        "Offhand",
        "Helm",
        "Body Armour",
        "Amulet",
        "Ring 1",
        "Ring 2",
        "Gloves",
        "Belt",
        "Boots",
        "Life Flask",
        "Mana Flask",
        "Charm 1",
        "Charm 2",
        "Charm 3",
    ];

    private readonly IUiDispatcher _dispatcher;
    private readonly ToastService _toasts;
    private readonly IOrchestrator _orchestrator;
    private readonly IMemoryService? _memory;
    private readonly IClipboard _clipboard;
    private readonly IClipboardWatcher? _clipboardWatcher;
    private readonly IClipboardWriteNotifier? _writeNotifier;
    private readonly IClock _clock;
    private readonly Action? _navigateLive;
    private readonly Action? _onMutation;
    private readonly Action? _onAutoCaptureStateChanged;
    private readonly Func<TimeSpan, Action, IDisposable> _highlightTimerFactory;
    private readonly AsyncRelayCommand _askCommand;
    private readonly AsyncRelayCommand _copyCommand;
    private readonly AsyncRelayCommand _deleteCommand;
    private readonly AsyncRelayCommand _saveCommand;
    private readonly AsyncRelayCommand _confirmClearCommand;
    private readonly AsyncRelayCommand _undoAutoCaptureCommand;
    private readonly RelayCommand _clearCommand;
    private readonly RelayCommand _cancelClearCommand;
    private readonly RelayCommand _toggleRawCommand;
    private readonly RelayCommand _toggleAutoCaptureCommand;
    private readonly RelayCommand _dismissAutoCaptureStatusCommand;
    private readonly RelayCommand<object?> _selectSlotCommand;
    private readonly object _autoCaptureGate = new();
    private readonly SemaphoreSlim _autoCaptureProcessGate = new(1, 1);
    private bool _updatingSlots;
    private GearSlotItemViewModel? _selectedSlotItem;
    private GearSlotItemViewModel? _hoveredSlot;
    private GearSlotItemViewModel _weaponSlot = null!;
    private GearSlotItemViewModel _offhandSlot = null!;
    private GearSlotItemViewModel _helmSlot = null!;
    private GearSlotItemViewModel _bodyArmourSlot = null!;
    private GearSlotItemViewModel _amuletSlot = null!;
    private GearSlotItemViewModel _ring1Slot = null!;
    private GearSlotItemViewModel _ring2Slot = null!;
    private GearSlotItemViewModel _glovesSlot = null!;
    private GearSlotItemViewModel _beltSlot = null!;
    private GearSlotItemViewModel _bootsSlot = null!;
    private GearSlotItemViewModel _lifeFlaskSlot = null!;
    private GearSlotItemViewModel _manaFlaskSlot = null!;
    private GearSlotItemViewModel _charm1Slot = null!;
    private GearSlotItemViewModel _charm2Slot = null!;
    private GearSlotItemViewModel _charm3Slot = null!;
    private GearSlotItemViewModel[] _paperDollSlots = [];
    private IReadOnlyList<GearSlotItemViewModel> _overflowSlots = [];
    private IReadOnlyList<GearSlotItemViewModel> _compactSlots = [];
    private bool _hasOverflowSlots;
    private bool _isRawExpanded;
    private bool _isConfirmingClearAll;
    private bool _isPoe2Profile = true;
    private bool _isAutoCaptureEnabled;
    private string? _lastAutoUpdatedSlot;
    private string _autoCaptureStatusText = string.Empty;
    private GearAutoCaptureStatusKind _autoCaptureStatusKind = GearAutoCaptureStatusKind.None;
    private int? _lastAutoCaptureRev;
    private string? _lastAutoCaptureUndoSlot;
    private uint _lastHandledSequence;
    private uint _lastSelfWriteSequence;
    private string? _lastSelfWriteHash;
    private double _lastSelfWriteMono;
    private IDisposable? _highlightTimer;
    private int _disposed;

    public GearViewModel(
        IUiDispatcher dispatcher,
        ToastService toasts,
        IOrchestrator orchestrator,
        IMemoryService? memory,
        IClipboard clipboard,
        Action? navigateLive = null,
        Action? onMutation = null,
        IClipboardWatcher? clipboardWatcher = null,
        IClipboardWriteNotifier? writeNotifier = null,
        Action? onAutoCaptureStateChanged = null,
        IClock? clock = null,
        Func<TimeSpan, Action, IDisposable>? highlightTimerFactory = null)
    {
        ArgumentNullException.ThrowIfNull(dispatcher);
        ArgumentNullException.ThrowIfNull(toasts);
        ArgumentNullException.ThrowIfNull(orchestrator);
        ArgumentNullException.ThrowIfNull(clipboard);
        _dispatcher = dispatcher;
        _toasts = toasts;
        _orchestrator = orchestrator;
        _memory = memory;
        _clipboard = clipboard;
        _navigateLive = navigateLive;
        _onMutation = onMutation;
        _clipboardWatcher = clipboardWatcher;
        _writeNotifier = writeNotifier ?? clipboard as IClipboardWriteNotifier;
        _onAutoCaptureStateChanged = onAutoCaptureStateChanged;
        _clock = clock ?? new SystemClock();
        _highlightTimerFactory = highlightTimerFactory ?? CreateDefaultHighlightTimer;

        _askCommand = new AsyncRelayCommand(AskAboutItemAsync, () => IsSelectedOccupied, HandleCommandError);
        _copyCommand = new AsyncRelayCommand(CopyRawAsync, () => IsSelectedOccupied, HandleCommandError);
        _deleteCommand = new AsyncRelayCommand(DeleteSlotAsync, () => IsSelectedOccupied, HandleCommandError);
        _saveCommand = new AsyncRelayCommand(SaveFromClipboardAsync, () => true, HandleCommandError);
        _clearCommand = new RelayCommand(StartClearAll, () => CanClearAll && !IsConfirmingClearAll, HandleCommandError);
        _confirmClearCommand = new AsyncRelayCommand(
            ConfirmClearAllAsync,
            () => IsConfirmingClearAll && OccupiedCount > 0,
            HandleCommandError);
        _cancelClearCommand = new RelayCommand(CancelClearAll, () => IsConfirmingClearAll, HandleCommandError);
        _toggleRawCommand = new RelayCommand(ToggleRaw);
        _toggleAutoCaptureCommand = new RelayCommand(ToggleAutoCapture, () => _isPoe2Profile);
        _undoAutoCaptureCommand = new AsyncRelayCommand(
            UndoAutoCaptureAsync,
            () => CanUndoAutoCapture,
            HandleCommandError);
        _dismissAutoCaptureStatusCommand = new RelayCommand(DismissAutoCaptureStatus);
        _selectSlotCommand = new RelayCommand<object?>(ExecuteSelectSlotCommand);

        RebuildPaperDollCache();

        if (_clipboardWatcher is not null)
        {
            _clipboardWatcher.ClipboardUpdated += OnClipboardWatcherUpdated;
        }

        if (_writeNotifier is not null)
        {
            _writeNotifier.TextWritten += OnClipboardTextWritten;
        }
    }

    public ObservableCollection<GearSlotItemViewModel> Slots { get; } = [];

    public string ProfileKey { get; set; } = "poe2";

    public GearSlotItemViewModel? SelectedSlotItem
    {
        get => _selectedSlotItem;
        set
        {
            if (_updatingSlots || ReferenceEquals(_selectedSlotItem, value))
            {
                return;
            }

            if (value is null && _selectedSlotItem is not null && Slots.Contains(_selectedSlotItem))
            {
                return;
            }

            SetSelected(value, resetRaw: true, notifySelection: true);
        }
    }

    public string? SelectedSlot => _selectedSlotItem?.Slot;

    public GearSlotItemViewModel? SelectedDetail => _selectedSlotItem;

    public GearSlotItemViewModel? PinnedSlot => _selectedSlotItem;

    public GearSlotItemViewModel? HoveredSlot => _hoveredSlot;

    public GearSlotItemViewModel? InspectedSlot => _hoveredSlot ?? _selectedSlotItem;

    public bool IsPeeking => _hoveredSlot is not null && !ReferenceEquals(_hoveredSlot, _selectedSlotItem);

    public string InspectorBadgeText => InspectedSlot is null ? string.Empty : (IsPeeking ? "Peeking" : "Pinned");

    public bool HasInspectorBadge => InspectedSlot is not null;

    public GearSlotItemViewModel WeaponSlot => _weaponSlot;

    public GearSlotItemViewModel OffhandSlot => _offhandSlot;

    public GearSlotItemViewModel HelmSlot => _helmSlot;

    public GearSlotItemViewModel BodyArmourSlot => _bodyArmourSlot;

    public GearSlotItemViewModel AmuletSlot => _amuletSlot;

    public GearSlotItemViewModel Ring1Slot => _ring1Slot;

    public GearSlotItemViewModel Ring2Slot => _ring2Slot;

    public GearSlotItemViewModel GlovesSlot => _glovesSlot;

    public GearSlotItemViewModel BeltSlot => _beltSlot;

    public GearSlotItemViewModel BootsSlot => _bootsSlot;

    public GearSlotItemViewModel LifeFlaskSlot => _lifeFlaskSlot;

    public GearSlotItemViewModel ManaFlaskSlot => _manaFlaskSlot;

    public GearSlotItemViewModel Charm1Slot => _charm1Slot;

    public GearSlotItemViewModel Charm2Slot => _charm2Slot;

    public GearSlotItemViewModel Charm3Slot => _charm3Slot;

    public IReadOnlyList<GearSlotItemViewModel> OverflowSlots => _overflowSlots;

    public bool HasOverflowSlots => _hasOverflowSlots;

    public IReadOnlyList<GearSlotItemViewModel> CompactSlots => _compactSlots;

    public bool InspectorIsOccupied => InspectedSlot?.Occupied == true;

    public bool ShowInspectorEmpty => !InspectorIsOccupied;

    public string InspectorSlotLabel => InspectedSlot?.Slot ?? string.Empty;

    public string InspectorDisplayName
    {
        get
        {
            GearSlotItemViewModel? item = InspectedSlot;
            if (item is null)
            {
                return string.Empty;
            }

            if (!item.Occupied)
            {
                return "Empty";
            }

            return string.IsNullOrWhiteSpace(item.Name) ? "Unnamed item" : item.Name;
        }
    }

    public string InspectorRarity => InspectedSlot?.Rarity ?? string.Empty;

    public string InspectorVisualKind => InspectedSlot?.VisualKind ?? "Empty";

    public string InspectorIconKey => InspectedSlot?.IconKey ?? "IconGear";

    public string InspectorSubtitle
    {
        get
        {
            GearSlotItemViewModel? item = InspectedSlot;
            if (item is null)
            {
                return string.Empty;
            }

            if (!item.Occupied)
            {
                return item.Slot;
            }

            string baseType = item.BaseType.Trim();
            if (baseType.Length > 0)
            {
                return baseType;
            }

            return item.ItemClass.Length > 0
                ? $"{item.ItemClass} · {item.Slot}"
                : item.Slot;
        }
    }

    public string InspectorMetaLine
    {
        get
        {
            GearSlotItemViewModel? item = InspectedSlot;
            if (item is null || !item.Occupied)
            {
                return string.Empty;
            }

            return item.BaseType.Trim().Length > 0 && item.ItemClass.Length > 0
                ? $"{item.ItemClass} · {item.Slot}"
                : string.Empty;
        }
    }

    public bool HasInspectorMeta => InspectorMetaLine.Length > 0;

    public string InspectorImplicitLine => InspectedSlot?.ImplicitLine ?? string.Empty;

    public bool HasInspectorImplicit => InspectorIsOccupied && InspectorImplicitLine.Length > 0;

    public IReadOnlyList<string> InspectorModLines => InspectedSlot?.ModLines ?? [];

    public bool HasInspectorModLines => InspectorIsOccupied && InspectorModLines.Count > 0;

    public bool HasNoInspectorMods => InspectorIsOccupied && !HasInspectorImplicit && !HasInspectorModLines;

    public string InspectorRawText => InspectedSlot?.RawText ?? string.Empty;

    public bool HasInspectorRawText => InspectorIsOccupied && InspectorRawText.Trim().Length > 0;

    public bool ShowInspectorRawText => !IsPeeking && IsRawExpanded && HasInspectorRawText;

    public bool ShowInspectorActions => InspectorIsOccupied && !IsPeeking;

    public bool ShowInspectorPeekHint => InspectorIsOccupied && IsPeeking;

    public bool InspectorShowSlotChip => InspectedSlot is not null;

    public string InspectorSlotChipText => InspectedSlot?.Slot ?? string.Empty;

    public string InspectorOnboardingHeading
    {
        get
        {
            GearSlotItemViewModel? item = InspectedSlot;
            if (item is null)
            {
                return OccupiedCount > 0 ? "Select an equipped slot" : "No gear saved yet";
            }

            return $"Nothing saved for {item.Slot} yet";
        }
    }

    public string InspectorOnboardingLead
    {
        get
        {
            GearSlotItemViewModel? item = InspectedSlot;
            if (item is null)
            {
                return OccupiedCount > 0
                    ? "Hover any slot to peek its stats, or click to pin it here."
                    : "Save what you are wearing so Backseat can judge upgrades against it.";
            }

            return item.IsSwap
                ? "Save what you use on weapon set 2 so Backseat can compare swaps too."
                : "Hover an item in Path of Exile 2 and press Ctrl+C (or sync from PoB2) to populate this slot.";
        }
    }

    public IReadOnlyList<GearGroupViewModel> Groups
    {
        get
        {
            var equipment = new List<GearSlotItemViewModel>();
            var flasks = new List<GearSlotItemViewModel>();
            foreach (GearSlotItemViewModel slot in Slots)
            {
                if (slot.Group == "flasks_charms")
                {
                    flasks.Add(slot);
                }
                else
                {
                    equipment.Add(slot);
                }
            }

            return
            [
                new GearGroupViewModel("equipment", "Equipment", equipment),
                new GearGroupViewModel("flasks_charms", "Flasks and charms", flasks),
            ];
        }
    }

    public int OccupiedCount => Slots.Count(slot => slot.Occupied);

    public int TotalCount => Slots.Count > 0 ? Slots.Count : FallbackSlotCount;

    public string GearMeta => $"{OccupiedCount} of {TotalCount} equipped";

    public bool HasSlots => Slots.Count > 0;

    public bool IsSelectedOccupied => _selectedSlotItem?.Occupied == true;

    public bool ShowOnboarding => !IsSelectedOccupied;

    public string OnboardingHeading
    {
        get
        {
            if (_selectedSlotItem is null)
            {
                return OccupiedCount > 0 ? "Select an equipped slot" : "No gear saved yet";
            }

            return $"Nothing saved for {_selectedSlotItem.Slot} yet";
        }
    }

    public string OnboardingLead
    {
        get
        {
            if (_selectedSlotItem is null)
            {
                return OccupiedCount > 0
                    ? "Pick a slot on the left to inspect its saved stats and affixes."
                    : "Save what you are wearing so Backseat can judge upgrades against it.";
            }

            return _selectedSlotItem.IsSwap
                ? "Save what you use on weapon set 2 so Backseat can compare swaps too."
                : "Save what you are wearing in this slot so Backseat can judge upgrades against it.";
        }
    }

    public bool ShowSlotChip => _selectedSlotItem is not null;

    public string SlotChipText => _selectedSlotItem?.Slot ?? string.Empty;

    public string DetailSlotLabel => _selectedSlotItem?.Slot ?? string.Empty;

    public string DetailItemName
    {
        get
        {
            if (_selectedSlotItem is null)
            {
                return string.Empty;
            }

            return string.IsNullOrWhiteSpace(_selectedSlotItem.Name) ? "Unnamed item" : _selectedSlotItem.Name;
        }
    }

    public string DetailRarity => _selectedSlotItem?.Rarity ?? string.Empty;

    public string DetailSubtitle
    {
        get
        {
            if (_selectedSlotItem is null)
            {
                return string.Empty;
            }

            string baseType = _selectedSlotItem.BaseType.Trim();
            if (baseType.Length > 0)
            {
                return baseType;
            }

            return _selectedSlotItem.ItemClass.Length > 0
                ? $"{_selectedSlotItem.ItemClass} · {_selectedSlotItem.Slot}"
                : _selectedSlotItem.Slot;
        }
    }

    public string DetailMetaLine
    {
        get
        {
            if (_selectedSlotItem is null)
            {
                return string.Empty;
            }

            return _selectedSlotItem.BaseType.Trim().Length > 0 && _selectedSlotItem.ItemClass.Length > 0
                ? $"{_selectedSlotItem.ItemClass} · {_selectedSlotItem.Slot}"
                : string.Empty;
        }
    }

    public bool HasDetailMeta => DetailMetaLine.Length > 0;

    public IReadOnlyList<string> DetailAffixes => _selectedSlotItem?.SummaryLines ?? [];

    public bool HasAffixes => DetailAffixes.Count > 0;

    public bool HasNoAffixes => !HasAffixes && IsSelectedOccupied;

    public string DetailRawText => _selectedSlotItem?.RawText ?? string.Empty;

    public bool HasRawText => DetailRawText.Trim().Length > 0;

    public bool IsRawExpanded
    {
        get => _isRawExpanded;
        private set
        {
            if (SetProperty(ref _isRawExpanded, value))
            {
                OnPropertyChanged(nameof(ShowRawText));
                OnPropertyChanged(nameof(ShowInspectorRawText));
                OnPropertyChanged(nameof(RawChevronIcon));
            }
        }
    }

    public bool ShowRawText => IsRawExpanded && HasRawText;

    public string RawChevronIcon => IsRawExpanded ? "IconChevronDown" : "IconChevronRight";

    public bool CanClearAll => OccupiedCount > 0;

    public bool IsConfirmingClearAll
    {
        get => _isConfirmingClearAll;
        private set
        {
            if (SetProperty(ref _isConfirmingClearAll, value))
            {
                OnPropertyChanged(nameof(ShowClearAllButton));
                OnPropertyChanged(nameof(ShowClearConfirm));
                _clearCommand.NotifyCanExecuteChanged();
                _confirmClearCommand.NotifyCanExecuteChanged();
                _cancelClearCommand.NotifyCanExecuteChanged();
            }
        }
    }

    public bool ShowClearAllButton => CanClearAll && !IsConfirmingClearAll;

    public bool ShowClearConfirm => IsConfirmingClearAll;

    public bool IsPoe2Profile => _isPoe2Profile;

    public bool IsAutoCaptureEnabled
    {
        get
        {
            lock (_autoCaptureGate)
            {
                return _isAutoCaptureEnabled;
            }
        }
        set => SetAutoCaptureEnabled(value);
    }

    public bool IsAutoCaptureListening
    {
        get
        {
            lock (_autoCaptureGate)
            {
                return _isAutoCaptureEnabled
                    && _isPoe2Profile
                    && Volatile.Read(ref _disposed) == 0;
            }
        }
    }

    public string AutoCaptureToggleLabel => IsAutoCaptureEnabled ? "Auto-equip: On" : "Auto-equip on Ctrl+C";

    public string ListeningLabel => ListeningLabelText;

    public string ListeningHint => ListeningHintText;

    public string? LastAutoUpdatedSlot
    {
        get => _lastAutoUpdatedSlot;
        private set => SetProperty(ref _lastAutoUpdatedSlot, value);
    }

    public string AutoCaptureStatusText
    {
        get => _autoCaptureStatusText;
        private set
        {
            if (SetProperty(ref _autoCaptureStatusText, value))
            {
                OnPropertyChanged(nameof(HasAutoCaptureStatus));
                OnPropertyChanged(nameof(IsAutoCaptureStatusUpdated));
                OnPropertyChanged(nameof(IsAutoCaptureStatusIgnored));
                OnPropertyChanged(nameof(IsAutoCaptureStatusInfo));
                OnPropertyChanged(nameof(ShowAutoCaptureBar));
                OnPropertyChanged(nameof(ShowAutoCaptureDismiss));
            }
        }
    }

    public GearAutoCaptureStatusKind AutoCaptureStatusKind
    {
        get => _autoCaptureStatusKind;
        private set
        {
            if (SetProperty(ref _autoCaptureStatusKind, value))
            {
                OnPropertyChanged(nameof(IsAutoCaptureStatusUpdated));
                OnPropertyChanged(nameof(IsAutoCaptureStatusIgnored));
                OnPropertyChanged(nameof(IsAutoCaptureStatusInfo));
            }
        }
    }

    public bool HasAutoCaptureStatus => !string.IsNullOrWhiteSpace(_autoCaptureStatusText);

    public bool IsAutoCaptureStatusUpdated => _autoCaptureStatusKind == GearAutoCaptureStatusKind.Updated && HasAutoCaptureStatus;

    public bool IsAutoCaptureStatusIgnored => _autoCaptureStatusKind == GearAutoCaptureStatusKind.Ignored && HasAutoCaptureStatus;

    public bool IsAutoCaptureStatusInfo => _autoCaptureStatusKind == GearAutoCaptureStatusKind.Info && HasAutoCaptureStatus;

    public bool ShowAutoCaptureBar => IsAutoCaptureListening || HasAutoCaptureStatus;

    public bool ShowAutoCaptureDismiss => !IsAutoCaptureListening && HasAutoCaptureStatus;

    public bool CanUndoAutoCapture => _lastAutoCaptureRev.HasValue
        && _memory is not null
        && IsAutoCaptureStatusUpdated;

    public ICommand AskAboutItemCommand => _askCommand;

    public ICommand CopyRawCommand => _copyCommand;

    public ICommand DeleteSlotCommand => _deleteCommand;

    public ICommand SaveFromClipboardCommand => _saveCommand;

    public ICommand ClearAllCommand => _clearCommand;

    public ICommand ConfirmClearAllCommand => _confirmClearCommand;

    public ICommand CancelClearAllCommand => _cancelClearCommand;

    public ICommand ToggleRawCommand => _toggleRawCommand;

    public ICommand ToggleAutoCaptureCommand => _toggleAutoCaptureCommand;

    public ICommand UndoAutoCaptureCommand => _undoAutoCaptureCommand;

    public ICommand DismissAutoCaptureStatusCommand => _dismissAutoCaptureStatusCommand;

    public ICommand SelectSlotCommand => _selectSlotCommand;

    public event Action<GearSlotItemViewModel>? SlotSelectionRequested;

    public event Action<string?>? SelectionChanged;

    public void UpdateSlots(IReadOnlyList<GearSlotInfo>? slots)
    {
        slots ??= [];
        if (SlotsAreEquivalent(slots))
        {
            return;
        }

        string? previousSlot = _selectedSlotItem?.Slot;
        string? previousRawText = _selectedSlotItem?.RawText;
        bool wasRawExpanded = _isRawExpanded;
        _updatingSlots = true;
        try
        {
            Slots.Clear();
            var seenGroups = new HashSet<string>(StringComparer.Ordinal);
            foreach (GearSlotInfo source in slots)
            {
                string groupKey = string.Equals(source.Group, "flasks_charms", StringComparison.Ordinal)
                    ? "flasks_charms"
                    : "equipment";
                bool showHeader = seenGroups.Add(groupKey);
                bool highlighted = _lastAutoUpdatedSlot is not null
                    && string.Equals(source.Slot, _lastAutoUpdatedSlot, StringComparison.Ordinal);
                Slots.Add(new GearSlotItemViewModel(source, showHeader, highlighted));
            }

            GearSlotItemViewModel? match = previousSlot is null
                ? null
                : Slots.FirstOrDefault(slot => string.Equals(slot.Slot, previousSlot, StringComparison.Ordinal));
            if (match is null)
            {
                match = Slots.FirstOrDefault(slot => slot.Occupied);
            }

            _selectedSlotItem = match;
            _hoveredSlot = null;
            RebuildPaperDollCache();
            SyncPinHoverFlags();
            bool rawUnchanged = match is not null
                && string.Equals(match.RawText, previousRawText, StringComparison.Ordinal);
            IsConfirmingClearAll = false;
            IsRawExpanded = wasRawExpanded && rawUnchanged;
        }
        finally
        {
            _updatingSlots = false;
        }

        NotifyAll();
        RefreshCommands();
        OnPropertyChanged(nameof(SelectedSlotItem));
    }

    private bool SlotsAreEquivalent(IReadOnlyList<GearSlotInfo> incoming)
    {
        if (incoming.Count != Slots.Count)
        {
            return false;
        }

        var seenGroups = new HashSet<string>(StringComparer.Ordinal);
        for (int index = 0; index < incoming.Count; index++)
        {
            GearSlotInfo source = incoming[index];
            GearSlotItemViewModel current = Slots[index];
            string groupKey = string.Equals(source.Group, "flasks_charms", StringComparison.Ordinal)
                ? "flasks_charms"
                : "equipment";
            string groupLabel = groupKey == "flasks_charms" ? "Flasks and charms" : "Equipment";
            bool showHeader = seenGroups.Add(groupKey);
            if (!string.Equals(current.Slot, source.Slot ?? string.Empty, StringComparison.Ordinal)
                || !string.Equals(current.Group, groupKey, StringComparison.Ordinal)
                || !string.Equals(current.GroupLabel, groupLabel, StringComparison.Ordinal)
                || current.ShowGroupHeader != showHeader
                || current.Occupied != source.Occupied
                || !string.Equals(current.Name, source.Name ?? string.Empty, StringComparison.Ordinal)
                || !string.Equals(current.BaseType, source.BaseType ?? string.Empty, StringComparison.Ordinal)
                || !string.Equals(current.ItemClass, source.ItemClass ?? string.Empty, StringComparison.Ordinal)
                || !string.Equals(current.Rarity, source.Rarity ?? string.Empty, StringComparison.Ordinal)
                || !string.Equals(current.RawText, source.RawText ?? string.Empty, StringComparison.Ordinal)
                || !current.SummaryLines.SequenceEqual(source.SummaryLines ?? []))
            {
                return false;
            }
        }

        return true;
    }

    public bool HasSlot(string? slot)
    {
        return !string.IsNullOrWhiteSpace(slot)
            && Slots.Any(item => string.Equals(item.Slot, slot, StringComparison.Ordinal));
    }

    public bool SelectSlot(string? slot, bool scrollIntoView = true)
    {
        if (string.IsNullOrWhiteSpace(slot))
        {
            return false;
        }

        GearSlotItemViewModel? match = Slots.FirstOrDefault(
            item => string.Equals(item.Slot, slot, StringComparison.Ordinal));
        if (match is null)
        {
            return false;
        }

        if (!ReferenceEquals(_selectedSlotItem, match))
        {
            SetSelected(match, resetRaw: true, notifySelection: true);
        }
        else if (_hoveredSlot is not null)
        {
            _hoveredSlot = null;
            SyncPinHoverFlags();
            NotifyInspectorChanged();
        }

        if (scrollIntoView)
        {
            SlotSelectionRequested?.Invoke(match);
        }

        return true;
    }

    public void SetHoveredSlot(GearSlotItemViewModel? slot)
    {
        if (ReferenceEquals(_hoveredSlot, slot))
        {
            return;
        }

        _hoveredSlot = slot;
        SyncPinHoverFlags();
        NotifyInspectorChanged();
    }

    public Task AskAboutItemAsync()
    {
        GearSlotItemViewModel? item = _selectedSlotItem;
        if (item is null || !item.Occupied)
        {
            return Task.CompletedTask;
        }

        try
        {
            _orchestrator.StageClipboardText(item.RawText);
            _navigateLive?.Invoke();
            string label = string.IsNullOrWhiteSpace(item.Name) ? item.Slot : item.Name;
            _toasts.ShowSuccess($"Staged {label} for your next question");
        }
        catch (Exception)
        {
            _toasts.ShowError("Could not stage this item");
        }

        return Task.CompletedTask;
    }

    public async Task CopyRawAsync()
    {
        GearSlotItemViewModel? item = _selectedSlotItem;
        if (item is null || !item.Occupied)
        {
            return;
        }

        string rawText = item.RawText;
        RecordSelfWriteText(rawText);
        try
        {
            await Task.Run(() => _clipboard.WriteText(rawText)).ConfigureAwait(true);
            await ShowToastAsync(success: true, "Copied raw item text").ConfigureAwait(true);
        }
        catch (Exception)
        {
            await ShowToastAsync(success: false, "Could not copy item text").ConfigureAwait(true);
        }
    }

    public async Task DeleteSlotAsync()
    {
        GearSlotItemViewModel? item = _selectedSlotItem;
        if (item is null || !item.Occupied)
        {
            return;
        }

        string slot = item.Slot;
        if (_memory is null)
        {
            try
            {
                bool removed = await _orchestrator.RemoveGearSlotAsync(slot).ConfigureAwait(true);
                await _dispatcher.InvokeAsync(() =>
                {
                    if (removed)
                    {
                        RefreshSlotsFromOrchestrator();
                        _toasts.ShowSuccess($"Removed {slot} from Gear Locker");
                        IsConfirmingClearAll = false;
                        _onMutation?.Invoke();
                    }
                    else
                    {
                        _toasts.ShowError("Could not remove this item");
                    }
                }).ConfigureAwait(true);
            }
            catch (Exception)
            {
                await ShowToastAsync(success: false, "Could not remove this item").ConfigureAwait(true);
            }

            return;
        }

        try
        {
            var op = new JsonObject
            {
                ["op"] = "gear.remove",
                ["slot"] = slot,
            };
            _memory.Apply(ProfileKey, new OpsRequest { Ops = [op] }, MemoryOrigin.Ui);
            _toasts.ShowSuccess($"Removed {slot} from Gear Locker");
            IsConfirmingClearAll = false;
            _onMutation?.Invoke();
        }
        catch (Exception)
        {
            _toasts.ShowError("Could not remove this item");
        }
    }

    public async Task SaveFromClipboardAsync()
    {
        if (_memory is null)
        {
            string? stagedMatchText = null;
            try
            {
                stagedMatchText = await Task.Run(() => _clipboard.ReadText()).ConfigureAwait(true);
            }
            catch (Exception)
            {
            }

            try
            {
                GearSaveResult result = !string.IsNullOrWhiteSpace(stagedMatchText)
                    ? await _orchestrator.SaveGearFromTextAsync(stagedMatchText).ConfigureAwait(true)
                    : await _orchestrator.SaveGearFromClipboardAsync().ConfigureAwait(true);
                await _dispatcher.InvokeAsync(() =>
                {
                    if (result.Saved)
                    {
                        RefreshSlotsFromOrchestrator();
                        string message = string.IsNullOrWhiteSpace(result.Slot)
                            ? "Saved item to Gear Locker"
                            : $"Saved item to {result.Slot}";
                        _toasts.ShowSuccess(message);
                        IsConfirmingClearAll = false;
                        _onMutation?.Invoke();
                        RemoveMatchingStagedClipboard(stagedMatchText);
                    }
                    else
                    {
                        string error = string.IsNullOrWhiteSpace(result.Error)
                            ? "Could not save this item"
                            : $"Could not save this item: {result.Error}";
                        _toasts.ShowError(error);
                    }
                }).ConfigureAwait(true);
            }
            catch (Exception ex)
            {
                await ShowToastAsync(
                    success: false,
                    $"Could not save this item: {RelativeTimeFormatter.ErrorText(ex)}").ConfigureAwait(true);
            }

            return;
        }

        string? clipboardText;
        try
        {
            clipboardText = await Task.Run(() => _clipboard.ReadText()).ConfigureAwait(true);
        }
        catch (Exception)
        {
            await ShowToastAsync(success: false, "Could not read the clipboard").ConfigureAwait(true);
            return;
        }

        if (string.IsNullOrWhiteSpace(clipboardText))
        {
            await ShowToastAsync(success: false, "Clipboard is empty").ConfigureAwait(true);
            return;
        }

        string clipText = clipboardText;
        string? selectedSlot = _selectedSlotItem?.Slot;
        await _dispatcher.InvokeAsync(() =>
        {
            try
            {
                var op = new JsonObject
                {
                    ["op"] = "gear.set",
                    ["item_text"] = clipText,
                };
                if (!string.IsNullOrWhiteSpace(selectedSlot))
                {
                    op["slot"] = selectedSlot;
                }

                ApplyResult result = _memory.Apply(
                    ProfileKey,
                    new OpsRequest { Ops = [op] },
                    MemoryOrigin.Ui);
                string fallback = string.IsNullOrWhiteSpace(selectedSlot)
                    ? "Saved item to Gear Locker"
                    : $"Saved item to {selectedSlot}";
                _toasts.ShowSuccess(string.IsNullOrWhiteSpace(result.Summary) ? fallback : result.Summary);
                IsConfirmingClearAll = false;
                _onMutation?.Invoke();
                RemoveMatchingStagedClipboard(clipText);
            }
            catch (Exception ex)
            {
                _toasts.ShowError($"Could not save this item: {RelativeTimeFormatter.ErrorText(ex)}");
            }
        }).ConfigureAwait(true);
    }

    private void RemoveMatchingStagedClipboard(string? text)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return;
        }

        try
        {
            _orchestrator.RemoveStagedClipboardByText(text);
        }
        catch (Exception)
        {
            // Staging cleanup is best-effort after a successful gear save.
        }
    }

    public Task ConfirmClearAllAsync()
    {
        if (!IsConfirmingClearAll)
        {
            return Task.CompletedTask;
        }

        List<string> occupiedSlots = Slots
            .Where(slot => slot.Occupied)
            .Select(slot => slot.Slot)
            .ToList();
        if (occupiedSlots.Count == 0)
        {
            IsConfirmingClearAll = false;
            return Task.CompletedTask;
        }

        if (_memory is null)
        {
            IsConfirmingClearAll = false;
            _toasts.ShowError("Could not clear saved gear");
            return Task.CompletedTask;
        }

        try
        {
            var ops = new List<JsonObject>(occupiedSlots.Count);
            foreach (string slot in occupiedSlots)
            {
                ops.Add(new JsonObject
                {
                    ["op"] = "gear.remove",
                    ["slot"] = slot,
                });
            }

            ApplyResult result = _memory.Apply(
                ProfileKey,
                new OpsRequest { Ops = ops, Confirm = true },
                MemoryOrigin.Ui);
            _toasts.ShowSuccess(string.IsNullOrWhiteSpace(result.Summary) ? "Cleared all saved gear" : result.Summary);
            IsConfirmingClearAll = false;
            _onMutation?.Invoke();
        }
        catch (Exception ex)
        {
            IsConfirmingClearAll = false;
            _toasts.ShowError($"Could not clear saved gear: {RelativeTimeFormatter.ErrorText(ex)}");
        }

        return Task.CompletedTask;
    }

    public void SetProfileContext(string profileKey, bool isPoe2)
    {
        string nextKey = string.IsNullOrWhiteSpace(profileKey) ? "poe2" : profileKey;
        bool profileChanged = !string.Equals(ProfileKey, nextKey, StringComparison.OrdinalIgnoreCase);
        bool modeChanged;
        bool shouldDisable;
        lock (_autoCaptureGate)
        {
            modeChanged = _isPoe2Profile != isPoe2;
            _isPoe2Profile = isPoe2;
            shouldDisable = !isPoe2 && _isAutoCaptureEnabled;
        }

        ProfileKey = nextKey;

        if (shouldDisable)
        {
            SetAutoCaptureEnabled(false, clearStatus: true);
        }
        else if (profileChanged)
        {
            ClearHighlight();
            ClearAutoCaptureStatus();
        }
        else if (modeChanged)
        {
            NotifyAutoCaptureState();
        }

        if (modeChanged)
        {
            _toggleAutoCaptureCommand.NotifyCanExecuteChanged();
        }
    }

    public async Task<bool> ProcessClipboardChangeAsync(uint sequenceNumber, CancellationToken ct = default)
    {
        if (Volatile.Read(ref _disposed) != 0 || ct.IsCancellationRequested || !IsAutoCaptureListening)
        {
            return false;
        }

        await _autoCaptureProcessGate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            if (Volatile.Read(ref _disposed) != 0 || ct.IsCancellationRequested || !IsAutoCaptureListening)
            {
                return false;
            }

            uint lastHandled;
            uint lastSelfSequence;
            string? selfHash;
            double selfMono;
            double now = _clock.MonotonicSeconds;
            lock (_autoCaptureGate)
            {
                lastHandled = _lastHandledSequence;
                lastSelfSequence = _lastSelfWriteSequence;
                selfHash = _lastSelfWriteHash;
                selfMono = _lastSelfWriteMono;
            }

            if (sequenceNumber != 0 && sequenceNumber == lastHandled)
            {
                return false;
            }

            if (sequenceNumber != 0 && sequenceNumber == lastSelfSequence)
            {
                return false;
            }

            string? raw;
            try
            {
                raw = await Task.Run(() => _clipboard.ReadText(StagingManager.MaxItemTextBytes), ct).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                return false;
            }
            catch (Exception)
            {
                return false;
            }

            if (string.IsNullOrWhiteSpace(raw))
            {
                return false;
            }

            string normalized = NormalizeLineEndings(raw).Trim();
            if (normalized.Length == 0)
            {
                return false;
            }

            string digest = ComputeHash(normalized);
            if (selfHash is not null
                && string.Equals(selfHash, digest, StringComparison.Ordinal)
                && now - selfMono <= DefaultSelfCopyWindowSeconds)
            {
                return false;
            }

            if (!ItemParser.IsPoe2ItemText(normalized))
            {
                // Ignore non-PoE2 clipboard text silently; never log or surface raw clipboard text.
                return false;
            }

            ParsedPoe2Item parsed;
            try
            {
                parsed = ItemParser.Parse(normalized);
            }
            catch (FormatException)
            {
                lock (_autoCaptureGate)
                {
                    _lastHandledSequence = sequenceNumber;
                }

                await _dispatcher.InvokeAsync(() =>
                {
                    if (!IsAutoCaptureListening)
                    {
                        return;
                    }

                    _lastAutoCaptureRev = null;
                    _lastAutoCaptureUndoSlot = null;
                    SetAutoCaptureStatus(IgnoredNonGearText, GearAutoCaptureStatusKind.Ignored);
                }).ConfigureAwait(false);
                return false;
            }

            bool applied = await _dispatcher.InvokeAsync(() => ApplyAutoCapturedItem(parsed)).ConfigureAwait(false);
            if (applied)
            {
                lock (_autoCaptureGate)
                {
                    _lastHandledSequence = sequenceNumber;
                }
            }

            return applied;
        }
        finally
        {
            _autoCaptureProcessGate.Release();
        }
    }

    public Task UndoAutoCaptureAsync()
    {
        int? rev = _lastAutoCaptureRev;
        string? undoSlot = _lastAutoCaptureUndoSlot;
        if (_memory is null || !rev.HasValue)
        {
            return Task.CompletedTask;
        }

        try
        {
            _memory.Undo(ProfileKey, rev.Value, MemoryOrigin.Undo);
            ClearHighlight();
            _lastAutoCaptureRev = null;
            _lastAutoCaptureUndoSlot = null;

            IReadOnlyList<GearSlotInfo>? refreshed = TryReadMemoryGearSlots();
            if (refreshed is not null)
            {
                UpdateSlots(refreshed);
            }

            string statusText = string.IsNullOrWhiteSpace(undoSlot)
                ? "Undid last gear update"
                : $"Undid update to {undoSlot}";
            SetAutoCaptureStatus(statusText, GearAutoCaptureStatusKind.Info);
            _onMutation?.Invoke();
        }
        catch (Exception ex)
        {
            _lastAutoCaptureRev = null;
            _lastAutoCaptureUndoSlot = null;
            RefreshAutoCaptureCommands();
            _toasts.ShowError($"Could not undo gear update: {RelativeTimeFormatter.ErrorText(ex)}");
        }

        return Task.CompletedTask;
    }

    public void Dispose()
    {
        // Disposal happens during app shutdown and must not raise
        // CanExecuteChanged notifications: WPF command bindings can reject
        // those from a non-UI thread.
        if (Interlocked.Exchange(ref _disposed, 1) != 0)
        {
            return;
        }

        bool wasAutoCaptureEnabled;
        lock (_autoCaptureGate)
        {
            wasAutoCaptureEnabled = _isAutoCaptureEnabled;
            _isAutoCaptureEnabled = false;
        }

        if (_clipboardWatcher is not null)
        {
            _clipboardWatcher.ClipboardUpdated -= OnClipboardWatcherUpdated;
            if (_onAutoCaptureStateChanged is null)
            {
                try
                {
                    _clipboardWatcher.Stop();
                }
                catch (Exception)
                {
                }
            }
        }

        if (_writeNotifier is not null)
        {
            _writeNotifier.TextWritten -= OnClipboardTextWritten;
        }

        if (wasAutoCaptureEnabled && _onAutoCaptureStateChanged is not null)
        {
            try
            {
                _onAutoCaptureStateChanged();
            }
            catch (Exception)
            {
            }
        }

        CancelHighlightTimer();
        GC.SuppressFinalize(this);
    }

    private void StartClearAll()
    {
        if (!CanClearAll)
        {
            return;
        }

        IsConfirmingClearAll = true;
    }

    private void CancelClearAll()
    {
        IsConfirmingClearAll = false;
    }

    private void ToggleRaw()
    {
        IsRawExpanded = !IsRawExpanded;
    }

    private void ToggleAutoCapture()
    {
        SetAutoCaptureEnabled(!IsAutoCaptureEnabled);
    }

    private void DismissAutoCaptureStatus()
    {
        ClearAutoCaptureStatus();
    }

    private void SetAutoCaptureEnabled(bool enabled, bool clearStatus = false)
    {
        bool next;
        bool changed;
        lock (_autoCaptureGate)
        {
            next = enabled && _isPoe2Profile && Volatile.Read(ref _disposed) == 0;
            changed = _isAutoCaptureEnabled != next;
            _isAutoCaptureEnabled = next;
        }

        if (!changed && !clearStatus)
        {
            return;
        }

        if (next)
        {
            ClearAutoCaptureStatus();
        }
        else if (clearStatus)
        {
            ClearHighlight();
            ClearAutoCaptureStatus();
        }

        NotifyAutoCaptureState();

        if (changed)
        {
            if (_onAutoCaptureStateChanged is not null)
            {
                _onAutoCaptureStateChanged();
            }
            else if (_clipboardWatcher is not null)
            {
                try
                {
                    if (next)
                    {
                        if (!_clipboardWatcher.IsRunning)
                        {
                            _clipboardWatcher.Start();
                        }
                    }
                    else if (_clipboardWatcher.IsRunning)
                    {
                        _clipboardWatcher.Stop();
                    }
                }
                catch (Exception)
                {
                }
            }
        }
    }

    private bool ApplyAutoCapturedItem(ParsedPoe2Item parsed)
    {
        if (!IsAutoCaptureListening)
        {
            return false;
        }

        if (_memory is null)
        {
            return false;
        }

        string? selectedSlot = _selectedSlotItem?.Slot;
        IReadOnlyList<string> allowedSlots = ItemParser.AllowedSlotsForItem(parsed);
        string? explicitSlot = !string.IsNullOrWhiteSpace(selectedSlot)
            && allowedSlots.Contains(selectedSlot, StringComparer.Ordinal)
            ? selectedSlot
            : null;

        var preRawBySlot = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (GearSlotItemViewModel slot in Slots)
        {
            preRawBySlot[slot.Slot] = NormalizeLineEndings(slot.RawText).Trim();
        }

        var op = new JsonObject
        {
            ["op"] = "gear.set",
            ["item_text"] = parsed.RawText,
        };
        if (explicitSlot is not null)
        {
            op["slot"] = explicitSlot;
        }

        ApplyResult result;
        try
        {
            result = _memory.Apply(
                ProfileKey,
                new OpsRequest { Ops = [op] },
                MemoryOrigin.Ui);
        }
        catch (Exception ex)
        {
            _toasts.ShowError($"Could not save this item: {RelativeTimeFormatter.ErrorText(ex)}");
            return false;
        }

        IReadOnlyList<GearSlotInfo>? updatedSlots = TryReadMemoryGearSlots();
        string resolvedSlot = ResolveUpdatedSlotName(parsed, explicitSlot, updatedSlots, preRawBySlot, result.Summary);

        if (updatedSlots is not null)
        {
            UpdateSlots(updatedSlots);
        }

        IsConfirmingClearAll = false;
        ApplyHighlight(resolvedSlot);
        SelectSlot(resolvedSlot, scrollIntoView: true);

        _lastAutoCaptureRev = !result.NoOp && result.Rev > 0 ? result.Rev : null;
        _lastAutoCaptureUndoSlot = resolvedSlot;

        string itemLabel = !string.IsNullOrWhiteSpace(parsed.Name)
            ? parsed.Name
            : (!string.IsNullOrWhiteSpace(parsed.BaseType) ? parsed.BaseType : parsed.ItemClass);
        SetAutoCaptureStatus($"Updated {resolvedSlot}: {itemLabel}", GearAutoCaptureStatusKind.Updated);
        _onMutation?.Invoke();
        return true;
    }

    private IReadOnlyList<GearSlotInfo>? TryReadMemoryGearSlots()
    {
        if (_memory is null)
        {
            return null;
        }

        try
        {
            IReadOnlyList<GearSlotInfo>? slots = _memory.GearSlots(ProfileKey);
            return slots is { Count: > 0 } ? slots : null;
        }
        catch (Exception)
        {
            return null;
        }
    }

    private static string ResolveUpdatedSlotName(
        ParsedPoe2Item parsed,
        string? explicitSlot,
        IReadOnlyList<GearSlotInfo>? updatedSlots,
        IReadOnlyDictionary<string, string> preRawBySlot,
        string? summary)
    {
        if (!string.IsNullOrWhiteSpace(explicitSlot))
        {
            return explicitSlot;
        }

        if (updatedSlots is { Count: > 0 })
        {
            string normalizedNew = NormalizeLineEndings(parsed.RawText).Trim();
            string? unchangedMatch = null;
            foreach (GearSlotInfo slot in updatedSlots)
            {
                if (!slot.Occupied)
                {
                    continue;
                }

                string normalizedCurrent = NormalizeLineEndings(slot.RawText ?? string.Empty).Trim();
                if (!string.Equals(normalizedCurrent, normalizedNew, StringComparison.Ordinal))
                {
                    continue;
                }

                if (!preRawBySlot.TryGetValue(slot.Slot, out string? previous)
                    || !string.Equals(previous, normalizedCurrent, StringComparison.Ordinal))
                {
                    return slot.Slot;
                }

                unchangedMatch ??= slot.Slot;
            }

            if (unchangedMatch is not null)
            {
                return unchangedMatch;
            }
        }

        if (!string.IsNullOrWhiteSpace(summary))
        {
            foreach (string slotName in LongestFirstSlots)
            {
                if (summary.Contains(slotName, StringComparison.OrdinalIgnoreCase))
                {
                    return slotName;
                }
            }
        }

        return parsed.Slot switch
        {
            "Ring" => "Ring 1",
            "Charm" => "Charm 1",
            _ => parsed.Slot,
        };
    }

    private void ApplyHighlight(string slotName)
    {
        CancelHighlightTimer();
        LastAutoUpdatedSlot = slotName;
        foreach (GearSlotItemViewModel item in Slots)
        {
            item.IsRecentlyUpdated = string.Equals(item.Slot, slotName, StringComparison.Ordinal);
        }

        _highlightTimer = _highlightTimerFactory(AutoCaptureHighlightDuration, () =>
        {
            if (Volatile.Read(ref _disposed) != 0)
            {
                return;
            }

            _dispatcher.BeginInvoke(() =>
            {
                if (Volatile.Read(ref _disposed) != 0)
                {
                    return;
                }

                if (string.Equals(_lastAutoUpdatedSlot, slotName, StringComparison.Ordinal))
                {
                    ClearHighlight();
                }
            });
        });
    }

    private void ClearHighlight()
    {
        CancelHighlightTimer();
        LastAutoUpdatedSlot = null;
        foreach (GearSlotItemViewModel item in Slots)
        {
            item.IsRecentlyUpdated = false;
        }
    }

    private void CancelHighlightTimer()
    {
        IDisposable? timer = Interlocked.Exchange(ref _highlightTimer, null);
        timer?.Dispose();
    }

    private void SetAutoCaptureStatus(string text, GearAutoCaptureStatusKind kind)
    {
        AutoCaptureStatusText = text;
        AutoCaptureStatusKind = kind;
        OnPropertyChanged(nameof(CanUndoAutoCapture));
        OnPropertyChanged(nameof(ShowAutoCaptureBar));
        OnPropertyChanged(nameof(ShowAutoCaptureDismiss));
        RefreshAutoCaptureCommands();
    }

    private void ClearAutoCaptureStatus()
    {
        _lastAutoCaptureRev = null;
        _lastAutoCaptureUndoSlot = null;
        AutoCaptureStatusKind = GearAutoCaptureStatusKind.None;
        AutoCaptureStatusText = string.Empty;
        OnPropertyChanged(nameof(CanUndoAutoCapture));
        OnPropertyChanged(nameof(ShowAutoCaptureBar));
        OnPropertyChanged(nameof(ShowAutoCaptureDismiss));
        RefreshAutoCaptureCommands();
    }

    private void NotifyAutoCaptureState()
    {
        OnPropertyChanged(nameof(IsAutoCaptureEnabled));
        OnPropertyChanged(nameof(IsAutoCaptureListening));
        OnPropertyChanged(nameof(AutoCaptureToggleLabel));
        OnPropertyChanged(nameof(ShowAutoCaptureBar));
        OnPropertyChanged(nameof(ShowAutoCaptureDismiss));
        OnPropertyChanged(nameof(CanUndoAutoCapture));
        RefreshAutoCaptureCommands();
    }

    private void RefreshAutoCaptureCommands()
    {
        if (_disposed != 0)
        {
            return;
        }

        _undoAutoCaptureCommand.NotifyCanExecuteChanged();
        _toggleAutoCaptureCommand.NotifyCanExecuteChanged();
    }

    private void OnClipboardWatcherUpdated(uint sequenceNumber)
    {
        if (Volatile.Read(ref _disposed) != 0 || !IsAutoCaptureListening)
        {
            return;
        }

        _ = HandleClipboardWatcherUpdatedAsync(sequenceNumber);
    }

    private async Task HandleClipboardWatcherUpdatedAsync(uint sequenceNumber)
    {
        try
        {
            await ProcessClipboardChangeAsync(sequenceNumber).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception)
        {
        }
    }

    private void OnClipboardTextWritten(ClipboardWriteRecord record)
    {
        if (record.NormalizedText is null)
        {
            return;
        }

        string normalized = NormalizeLineEndings(record.NormalizedText).Trim();
        string digest = ComputeHash(normalized);
        lock (_autoCaptureGate)
        {
            _lastSelfWriteSequence = record.SequenceNumber;
            _lastSelfWriteHash = digest;
            _lastSelfWriteMono = record.MonotonicSeconds;
        }
    }

    private void RecordSelfWriteText(string text)
    {
        string normalized = NormalizeLineEndings(text).Trim();
        string digest = ComputeHash(normalized);
        double now = _clock.MonotonicSeconds;
        lock (_autoCaptureGate)
        {
            _lastSelfWriteHash = digest;
            _lastSelfWriteMono = now;
        }
    }

    private static string NormalizeLineEndings(string text)
    {
        return text.Replace("\r\n", "\n", StringComparison.Ordinal)
            .Replace('\r', '\n');
    }

    private static string ComputeHash(string normalized)
    {
        byte[] bytes = Encoding.UTF8.GetBytes(normalized);
        byte[] hash = SHA256.HashData(bytes);
        return Convert.ToHexString(hash).ToLowerInvariant();
    }

    private static IDisposable CreateDefaultHighlightTimer(TimeSpan delay, Action callback)
    {
        return new Timer(
            _ => callback(),
            null,
            delay,
            Timeout.InfiniteTimeSpan);
    }

    private void SetSelected(GearSlotItemViewModel? item, bool resetRaw, bool notifySelection)
    {
        _selectedSlotItem = item;
        _hoveredSlot = null;
        SyncPinHoverFlags();
        if (resetRaw)
        {
            IsRawExpanded = false;
        }

        if (item is not null)
        {
            IsConfirmingClearAll = false;
        }

        NotifySelectionChanged();
        RefreshCommands();
        if (notifySelection)
        {
            SelectionChanged?.Invoke(item?.Slot);
        }
    }

    private void ExecuteSelectSlotCommand(object? parameter)
    {
        switch (parameter)
        {
            case GearSlotItemViewModel slotVm:
                if (Slots.Contains(slotVm))
                {
                    SetSelected(slotVm, resetRaw: true, notifySelection: true);
                }
                else if (slotVm.IsPlaceholder)
                {
                    SetSelected(slotVm, resetRaw: true, notifySelection: false);
                }
                else
                {
                    SelectSlot(slotVm.Slot, scrollIntoView: false);
                }

                break;
            case string slotName:
                SelectSlot(slotName, scrollIntoView: false);
                break;
        }
    }

    private void RebuildPaperDollCache()
    {
        var byKey = new Dictionary<string, GearSlotItemViewModel>(PaperDollSlotSpecs.Length, StringComparer.OrdinalIgnoreCase);
        var resolved = new List<GearSlotItemViewModel>(PaperDollSlotSpecs.Length);
        var matchedRefs = new HashSet<GearSlotItemViewModel>(ReferenceEqualityComparer.Instance);

        foreach ((string key, string group, string? alias) in PaperDollSlotSpecs)
        {
            GearSlotItemViewModel slot = ResolvePaperDollSlot(key, group, alias);
            byKey[key] = slot;
            resolved.Add(slot);
            if (!slot.IsPlaceholder)
            {
                matchedRefs.Add(slot);
            }
        }

        _weaponSlot = byKey["Weapon"];
        _offhandSlot = byKey["Offhand"];
        _helmSlot = byKey["Helm"];
        _bodyArmourSlot = byKey["Body Armour"];
        _amuletSlot = byKey["Amulet"];
        _ring1Slot = byKey["Ring 1"];
        _ring2Slot = byKey["Ring 2"];
        _glovesSlot = byKey["Gloves"];
        _beltSlot = byKey["Belt"];
        _bootsSlot = byKey["Boots"];
        _lifeFlaskSlot = byKey["Life Flask"];
        _manaFlaskSlot = byKey["Mana Flask"];
        _charm1Slot = byKey["Charm 1"];
        _charm2Slot = byKey["Charm 2"];
        _charm3Slot = byKey["Charm 3"];
        _paperDollSlots = resolved.ToArray();

        var overflow = new List<GearSlotItemViewModel>();
        foreach (GearSlotItemViewModel slot in Slots)
        {
            if (!matchedRefs.Contains(slot))
            {
                overflow.Add(slot);
            }
        }

        _overflowSlots = overflow;
        _hasOverflowSlots = overflow.Count > 0;

        var compact = new List<GearSlotItemViewModel>(CompactSlotOrder.Length + overflow.Count);
        foreach (string name in CompactSlotOrder)
        {
            GearSlotItemViewModel slot = byKey[name];
            if (slot.IsPlaceholder && (name == "Charm 2" || name == "Charm 3"))
            {
                continue;
            }

            compact.Add(slot);
        }

        compact.AddRange(overflow);
        _compactSlots = compact;
    }

    private GearSlotItemViewModel ResolvePaperDollSlot(string primaryName, string group, string? alternateName = null)
    {
        GearSlotItemViewModel? occupiedMatch = null;
        GearSlotItemViewModel? emptyMatch = null;
        foreach (GearSlotItemViewModel slot in Slots)
        {
            bool matches = string.Equals(slot.Slot, primaryName, StringComparison.OrdinalIgnoreCase)
                || (alternateName is not null && string.Equals(slot.Slot, alternateName, StringComparison.OrdinalIgnoreCase));
            if (!matches)
            {
                continue;
            }

            if (slot.Occupied)
            {
                occupiedMatch ??= slot;
                if (string.Equals(slot.Slot, primaryName, StringComparison.OrdinalIgnoreCase))
                {
                    return slot;
                }
            }
            else
            {
                emptyMatch ??= slot;
            }
        }

        if (occupiedMatch is not null)
        {
            return occupiedMatch;
        }

        if (emptyMatch is not null)
        {
            return emptyMatch;
        }

        return new GearSlotItemViewModel(
            new GearSlotInfo
            {
                Slot = primaryName,
                Group = group,
                Occupied = false,
            },
            showGroupHeader: false,
            isPlaceholder: true);
    }

    private void SyncPinHoverFlags()
    {
        foreach (GearSlotItemViewModel slot in Slots)
        {
            slot.IsPinned = ReferenceEquals(slot, _selectedSlotItem);
            slot.IsHovered = ReferenceEquals(slot, _hoveredSlot);
        }

        foreach (GearSlotItemViewModel slot in _paperDollSlots)
        {
            if (slot.IsPlaceholder)
            {
                slot.IsPinned = ReferenceEquals(slot, _selectedSlotItem);
                slot.IsHovered = ReferenceEquals(slot, _hoveredSlot);
            }
        }
    }

    private void NotifySelectionChanged()
    {
        OnPropertyChanged(nameof(SelectedSlotItem));
        OnPropertyChanged(nameof(SelectedSlot));
        OnPropertyChanged(nameof(SelectedDetail));
        OnPropertyChanged(nameof(PinnedSlot));
        OnPropertyChanged(nameof(IsSelectedOccupied));
        OnPropertyChanged(nameof(ShowOnboarding));
        OnPropertyChanged(nameof(OnboardingHeading));
        OnPropertyChanged(nameof(OnboardingLead));
        OnPropertyChanged(nameof(ShowSlotChip));
        OnPropertyChanged(nameof(SlotChipText));
        OnPropertyChanged(nameof(DetailSlotLabel));
        OnPropertyChanged(nameof(DetailItemName));
        OnPropertyChanged(nameof(DetailRarity));
        OnPropertyChanged(nameof(DetailSubtitle));
        OnPropertyChanged(nameof(DetailMetaLine));
        OnPropertyChanged(nameof(HasDetailMeta));
        OnPropertyChanged(nameof(DetailAffixes));
        OnPropertyChanged(nameof(HasAffixes));
        OnPropertyChanged(nameof(HasNoAffixes));
        OnPropertyChanged(nameof(DetailRawText));
        OnPropertyChanged(nameof(HasRawText));
        OnPropertyChanged(nameof(ShowRawText));
        OnPropertyChanged(nameof(IsRawExpanded));
        OnPropertyChanged(nameof(RawChevronIcon));
        OnPropertyChanged(nameof(IsConfirmingClearAll));
        OnPropertyChanged(nameof(ShowClearAllButton));
        OnPropertyChanged(nameof(ShowClearConfirm));
        NotifyInspectorChanged();
    }

    private void NotifyInspectorChanged()
    {
        OnPropertyChanged(nameof(HoveredSlot));
        OnPropertyChanged(nameof(InspectedSlot));
        OnPropertyChanged(nameof(IsPeeking));
        OnPropertyChanged(nameof(InspectorBadgeText));
        OnPropertyChanged(nameof(HasInspectorBadge));
        OnPropertyChanged(nameof(InspectorIsOccupied));
        OnPropertyChanged(nameof(ShowInspectorEmpty));
        OnPropertyChanged(nameof(InspectorSlotLabel));
        OnPropertyChanged(nameof(InspectorDisplayName));
        OnPropertyChanged(nameof(InspectorRarity));
        OnPropertyChanged(nameof(InspectorVisualKind));
        OnPropertyChanged(nameof(InspectorIconKey));
        OnPropertyChanged(nameof(InspectorSubtitle));
        OnPropertyChanged(nameof(InspectorMetaLine));
        OnPropertyChanged(nameof(HasInspectorMeta));
        OnPropertyChanged(nameof(InspectorImplicitLine));
        OnPropertyChanged(nameof(HasInspectorImplicit));
        OnPropertyChanged(nameof(InspectorModLines));
        OnPropertyChanged(nameof(HasInspectorModLines));
        OnPropertyChanged(nameof(HasNoInspectorMods));
        OnPropertyChanged(nameof(InspectorRawText));
        OnPropertyChanged(nameof(HasInspectorRawText));
        OnPropertyChanged(nameof(ShowInspectorRawText));
        OnPropertyChanged(nameof(ShowInspectorActions));
        OnPropertyChanged(nameof(ShowInspectorPeekHint));
        OnPropertyChanged(nameof(InspectorShowSlotChip));
        OnPropertyChanged(nameof(InspectorSlotChipText));
        OnPropertyChanged(nameof(InspectorOnboardingHeading));
        OnPropertyChanged(nameof(InspectorOnboardingLead));
    }

    private void NotifyAll()
    {
        OnPropertyChanged(string.Empty);
    }

    private void RefreshCommands()
    {
        _askCommand.NotifyCanExecuteChanged();
        _copyCommand.NotifyCanExecuteChanged();
        _deleteCommand.NotifyCanExecuteChanged();
        _clearCommand.NotifyCanExecuteChanged();
        _confirmClearCommand.NotifyCanExecuteChanged();
        _cancelClearCommand.NotifyCanExecuteChanged();
    }

    private void HandleCommandError(Exception exception)
    {
        _dispatcher.BeginInvoke(() => _toasts.ShowError(RelativeTimeFormatter.ErrorText(exception)));
    }

    private async Task ShowToastAsync(bool success, string message)
    {
        await _dispatcher.InvokeAsync(() =>
        {
            if (success)
            {
                _toasts.ShowSuccess(message);
            }
            else
            {
                _toasts.ShowError(message);
            }
        }).ConfigureAwait(true);
    }

    private void RefreshSlotsFromOrchestrator()
    {
        try
        {
            IReadOnlyList<GearSlotInfo> slots = _orchestrator.GetGearSlots() ?? [];
            UpdateSlots(slots);
        }
        catch (Exception)
        {
        }
    }
}

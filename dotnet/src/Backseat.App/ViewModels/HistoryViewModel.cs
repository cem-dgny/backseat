using System.Collections.ObjectModel;
using System.Globalization;
using System.Windows.Input;
using Backseat.App.Infrastructure;
using Backseat.Core.Contracts;

namespace Backseat.App.ViewModels;

public sealed class HistoryEntryViewModel : ObservableObject
{
    private readonly HistoryViewModel _owner;
    private readonly AsyncRelayCommand _undoCommand;

    public HistoryEntryViewModel(MemoryHistoryEntry source, HistoryViewModel owner)
    {
        ArgumentNullException.ThrowIfNull(source);
        ArgumentNullException.ThrowIfNull(owner);
        _owner = owner;
        Rev = source.Rev;
        Summary = HumanizeSummary(source.Summary);
        Kinds = source.Kinds;
        Ts = source.Ts;
        Undone = source.Undone;
        Undoable = source.Undoable;
        KindIcon = KindIconFor(source.Kinds);
        OriginLabel = OriginLabelFor(source.Origin);
        RelativeTime = RelativeTimeFormatter.FormatRelative(source.Ts, useYesterday: true);
        MetaText = BuildMeta();
        RevisionTooltip = MetaText.Length > 0
            ? $"{MetaText} · Revision {Rev}"
            : $"Revision {Rev}";
        _undoCommand = new AsyncRelayCommand(
            () => _owner.UndoRevisionAsync(Rev),
            () => CanUndo,
            exception => _owner.ReportCommandError(exception));
    }

    public int Rev { get; }

    public string Summary { get; }

    public IReadOnlyList<ChangeKind> Kinds { get; }

    public string Ts { get; }

    public bool Undone { get; }

    public bool Undoable { get; }

    public string KindIcon { get; }

    public string OriginLabel { get; }

    public string RelativeTime { get; }

    public string MetaText { get; }

    public string RevisionTooltip { get; }

    public bool CanUndo => !Undone && Undoable && !_owner.IsUndoing;

    public bool ShowUndoButton => CanUndo;

    public bool ShowUndoneLabel => Undone;

    public string UndoAutomationName => $"Undo: {Summary}";

    public ICommand UndoCommand => _undoCommand;

    internal void RefreshState()
    {
        OnPropertyChanged(nameof(CanUndo));
        OnPropertyChanged(nameof(ShowUndoButton));
        _undoCommand.NotifyCanExecuteChanged();
    }

    private string BuildMeta()
    {
        var parts = new List<string>(2);
        if (OriginLabel.Length > 0)
        {
            parts.Add(OriginLabel);
        }

        if (RelativeTime.Length > 0)
        {
            parts.Add(RelativeTime);
        }

        return string.Join(" · ", parts);
    }

    public static string HumanizeSummary(string? summary)
    {
        if (string.IsNullOrWhiteSpace(summary))
        {
            return string.Empty;
        }

        string trimmed = summary.Trim();
        if (trimmed.StartsWith("Saved topic -> ", StringComparison.OrdinalIgnoreCase))
        {
            string slug = trimmed["Saved topic -> ".Length..].Trim();
            return $"Saved note: {FormatTopicTitle(slug)}";
        }

        if (trimmed.StartsWith("Removed topic -> ", StringComparison.OrdinalIgnoreCase))
        {
            string slug = trimmed["Removed topic -> ".Length..].Trim();
            return $"Removed note: {FormatTopicTitle(slug)}";
        }

        if (trimmed.StartsWith("Saved memory -> ", StringComparison.OrdinalIgnoreCase))
        {
            string detail = trimmed["Saved memory -> ".Length..].Trim();
            return detail.Length > 0 ? $"Saved note: {detail}" : "Saved note";
        }

        if (trimmed.StartsWith("Updated memory -> ", StringComparison.OrdinalIgnoreCase))
        {
            string detail = trimmed["Updated memory -> ".Length..].Trim();
            return detail.Length > 0 ? $"Updated note: {detail}" : "Updated note";
        }

        if (trimmed.StartsWith("Logged milestone -> ", StringComparison.OrdinalIgnoreCase))
        {
            string detail = trimmed["Logged milestone -> ".Length..].Trim();
            return detail.Length > 0 ? $"Logged milestone: {detail}" : "Logged milestone";
        }

        return trimmed switch
        {
            "Saved memory" => "Saved note",
            "Updated memory" => "Updated note",
            "Forgot memory" => "Removed note",
            _ => summary,
        };
    }

    private static string FormatTopicTitle(string slug)
    {
        if (string.IsNullOrWhiteSpace(slug))
        {
            return "Untitled";
        }

        string[] words = slug
            .Split(['-', '_', ' '], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        if (words.Length == 0)
        {
            return slug;
        }

        for (int i = 0; i < words.Length; i++)
        {
            string word = words[i];
            if (word.Length == 1)
            {
                words[i] = word.ToUpper(CultureInfo.InvariantCulture);
            }
            else
            {
                words[i] = char.ToUpper(word[0], CultureInfo.InvariantCulture) + word[1..];
            }
        }

        return string.Join(' ', words);
    }

    public static string KindIconFor(IReadOnlyList<ChangeKind>? kinds)
    {
        if (kinds is null || kinds.Count == 0)
        {
            return "IconFile";
        }

        return kinds[0] switch
        {
            ChangeKind.Gear => "IconShield",
            ChangeKind.Skills => "IconGem",
            ChangeKind.Passives => "IconNodes",
            ChangeKind.Character => "IconUser",
            ChangeKind.Loadout => "IconLayers",
            ChangeKind.Handoff => "IconFold",
            ChangeKind.Goals => "IconPin",
            ChangeKind.Notes => "IconFile",
            ChangeKind.PlayerProfile => "IconUser",
            ChangeKind.Memory => "IconBook",
            ChangeKind.MemoryTopic => "IconFile",
            ChangeKind.MemoryJournal => "IconClock",
            ChangeKind.Soul => "IconSpark",
            _ => "IconFile",
        };
    }

    public static string OriginLabelFor(MemoryOrigin origin)
    {
        return origin switch
        {
            MemoryOrigin.Agent => "Backseat in chat",
            MemoryOrigin.Ui => "You, Character view",
            MemoryOrigin.Hotkey => "Ctrl+Shift+G",
            MemoryOrigin.Cli => "Command line",
            MemoryOrigin.Undo => "Undo",
            MemoryOrigin.Compaction => "Compaction",
            MemoryOrigin.Reset => "New chat",
            MemoryOrigin.Recovered => "Restored from history",
            _ => "Unknown",
        };
    }
}

/// <summary>
/// Revision history drawer state: loads the last 20 entries on open and after
/// mutations, supports one-click undo, retry on errors, and Escape close.
/// </summary>
public sealed class HistoryViewModel : ObservableObject
{
    public const int PageSize = 20;

    private readonly ToastService _toasts;
    private readonly IMemoryService? _memory;
    private readonly Func<string?>? _profileKeyProvider;
    private readonly AsyncRelayCommand _retryCommand;
    private readonly RelayCommand _closeCommand;
    private bool _isOpen;
    private bool _isLoading;
    private bool _isUndoing;
    private string? _error;
    private string? _loadedProfile;
    private int _sequence;

    public HistoryViewModel(
        IUiDispatcher dispatcher,
        ToastService toasts,
        IMemoryService? memory,
        Func<string?>? profileKeyProvider = null)
    {
        ArgumentNullException.ThrowIfNull(dispatcher);
        ArgumentNullException.ThrowIfNull(toasts);
        _toasts = toasts;
        _memory = memory;
        _profileKeyProvider = profileKeyProvider;
        _retryCommand = new AsyncRelayCommand(ReloadAsync, () => IsOpen && !IsLoading);
        _closeCommand = new RelayCommand(Close);
    }

    public ObservableCollection<HistoryEntryViewModel> Entries { get; } = [];

    public bool IsOpen
    {
        get => _isOpen;
        private set
        {
            if (SetProperty(ref _isOpen, value))
            {
                NotifyState();
                _retryCommand.NotifyCanExecuteChanged();
            }
        }
    }

    public bool IsLoading
    {
        get => _isLoading;
        private set
        {
            if (SetProperty(ref _isLoading, value))
            {
                NotifyState();
                _retryCommand.NotifyCanExecuteChanged();
            }
        }
    }

    public bool IsUndoing
    {
        get => _isUndoing;
        private set
        {
            if (SetProperty(ref _isUndoing, value))
            {
                foreach (HistoryEntryViewModel entry in Entries)
                {
                    entry.RefreshState();
                }

                OnPropertyChanged(nameof(ShowEntries));
            }
        }
    }

    public string? Error
    {
        get => _error;
        private set
        {
            if (SetProperty(ref _error, value))
            {
                NotifyState();
            }
        }
    }

    public string MetaText => Entries.Count > 0 ? $"Last {Entries.Count} changes" : "";

    public bool HasError => !IsLoading && !string.IsNullOrEmpty(Error);

    public bool IsEmpty => !IsLoading && !HasError && Entries.Count == 0;

    public bool ShowEntries => !IsLoading && !HasError && Entries.Count > 0;

    public string? LoadedProfile => _loadedProfile;

    public ICommand RetryCommand => _retryCommand;

    public ICommand CloseCommand => _closeCommand;

    public event Action? Closed;

    public Task ToggleAsync()
    {
        return IsOpen ? Task.CompletedTask : OpenAsync();
    }

    public Task OpenAsync()
    {
        IsOpen = true;
        return LoadCoreAsync(reset: true);
    }

    public Task ReloadAsync()
    {
        if (!IsOpen)
        {
            return Task.CompletedTask;
        }

        return LoadCoreAsync(reset: false);
    }

    public Task ReloadIfOpenAsync()
    {
        return IsOpen ? ReloadAsync() : Task.CompletedTask;
    }

    public void Close()
    {
        if (!IsOpen)
        {
            return;
        }

        _sequence++;
        IsOpen = false;
        IsLoading = false;
        Closed?.Invoke();
    }

    public bool HandleEscape()
    {
        if (!IsOpen)
        {
            return false;
        }

        Close();
        return true;
    }

    public Task UndoRevisionAsync(int rev)
    {
        if (IsUndoing || !IsOpen)
        {
            return Task.CompletedTask;
        }

        if (_memory is null)
        {
            _toasts.ShowError("Undo is unavailable");
            return Task.CompletedTask;
        }

        string profile = ResolveProfile();
        IsUndoing = true;
        try
        {
            ApplyResult result = _memory.Undo(profile, rev, MemoryOrigin.Ui);
            string summary = string.IsNullOrWhiteSpace(result.Summary) ? $"Undid revision {rev}" : result.Summary;
            _toasts.ShowSuccess(summary);
            LoadCoreAsync(reset: false);
        }
        catch (Exception ex)
        {
            _toasts.ShowError($"Could not undo change: {RelativeTimeFormatter.ErrorText(ex)}");
        }
        finally
        {
            IsUndoing = false;
        }

        return Task.CompletedTask;
    }

    internal void ReportCommandError(Exception exception)
    {
        _toasts.ShowError(RelativeTimeFormatter.ErrorText(exception));
    }

    private string ResolveProfile()
    {
        string? profile = _profileKeyProvider?.Invoke();
        if (!string.IsNullOrWhiteSpace(profile))
        {
            return profile;
        }

        return _loadedProfile ?? "poe2";
    }

    private Task LoadCoreAsync(bool reset)
    {
        int sequence = ++_sequence;
        string profile = ResolveProfile();
        if (reset || !string.Equals(_loadedProfile, profile, StringComparison.Ordinal))
        {
            Entries.Clear();
            NotifyState();
        }

        _loadedProfile = profile;
        IsLoading = true;
        Error = null;
        try
        {
            if (_memory is null)
            {
                Entries.Clear();
                Error = "History is unavailable";
                return Task.CompletedTask;
            }

            IReadOnlyList<MemoryHistoryEntry> entries = _memory.History(profile, PageSize);
            if (sequence != _sequence)
            {
                return Task.CompletedTask;
            }

            Entries.Clear();
            foreach (MemoryHistoryEntry entry in entries)
            {
                Entries.Add(new HistoryEntryViewModel(entry, this));
            }
        }
        catch (Exception ex)
        {
            if (sequence == _sequence)
            {
                Entries.Clear();
                Error = RelativeTimeFormatter.ErrorText(ex);
            }
        }
        finally
        {
            if (sequence == _sequence)
            {
                IsLoading = false;
                NotifyState();
            }
        }

        return Task.CompletedTask;
    }

    private void NotifyState()
    {
        OnPropertyChanged(nameof(HasError));
        OnPropertyChanged(nameof(IsEmpty));
        OnPropertyChanged(nameof(ShowEntries));
        OnPropertyChanged(nameof(MetaText));
    }
}

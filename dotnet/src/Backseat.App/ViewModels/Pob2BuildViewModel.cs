using System.Globalization;
using System.IO;
using Backseat.App.Infrastructure;
using Backseat.Core.Contracts;
using Backseat.Core.Poe2;
using Microsoft.Win32;

namespace Backseat.App.ViewModels;

/// <summary>
/// UI state for the Path of Building 2 build card shown on PoE2 profiles.
/// Wraps <see cref="IPob2BuildService"/> with inline paste-code and two-step
/// clear flows, preserving the last valid summary when an import fails.
/// </summary>
public sealed class Pob2BuildViewModel : ObservableObject
{
    private const string MissingServiceMessage = "PoB2 build sync is unavailable.";
    private const string EmptyShareCodeMessage = "Paste a PoB2 export code to import.";
    private const string DefaultSourceLabel = "Synced build";
    private const string SharedCodeSourceLabel = "Shared code";

    private readonly IPob2BuildService? _service;
    private readonly Func<string?> _pickXmlFile;
    private readonly IClock _clock;
    private string _profileKey;
    private Pob2BuildSummary? _summary;
    private bool _isSyncing;
    private string _errorMessage = string.Empty;
    private bool _isPasteCodeOpen;
    private string _shareCodeText = string.Empty;
    private bool _isConfirmingClear;

    public Pob2BuildViewModel(
        IPob2BuildService? service = null,
        string profileKey = "poe2",
        Func<string?>? pickXmlFile = null,
        IClock? clock = null)
    {
        _service = service;
        _profileKey = NormalizeProfileKey(profileKey);
        _pickXmlFile = pickXmlFile ?? PickXmlFileWithDialog;
        _clock = clock ?? new SystemClock();
        ImportXmlCommand = new AsyncRelayCommand(ImportXmlAsync, () => !IsSyncing, OnCommandError);
        TogglePasteCodeCommand = new RelayCommand(TogglePasteCode, () => !IsSyncing);
        SubmitShareCodeCommand = new AsyncRelayCommand(SubmitShareCodeAsync, () => !IsSyncing, OnCommandError);
        CancelPasteCodeCommand = new RelayCommand(CancelPasteCode);
        SyncNowCommand = new AsyncRelayCommand(SyncNowAsync, () => !IsSyncing && HasSourcePath, OnCommandError);
        RequestClearCommand = new RelayCommand(RequestClear, () => !IsSyncing && HasSummary);
        ConfirmClearCommand = new AsyncRelayCommand(ConfirmClearAsync, () => !IsSyncing && IsConfirmingClear, OnCommandError);
        CancelClearCommand = new RelayCommand(CancelClear);
        LoadSummaryFromService();
    }

    public string ProfileKey => _profileKey;

    public Pob2BuildSummary? Summary => _summary;

    public bool HasSummary => _summary is not null;

    public bool IsEmpty => _summary is null;

    public bool HasSourcePath => !string.IsNullOrWhiteSpace(_summary?.SourcePath);

    public bool IsSyncing
    {
        get => _isSyncing;
        private set
        {
            if (SetProperty(ref _isSyncing, value))
            {
                OnPropertyChanged(nameof(StatusText));
                NotifyCommandStates();
            }
        }
    }

    public string StatusText => IsSyncing ? "Syncing..." : string.Empty;

    public string ErrorMessage
    {
        get => _errorMessage;
        private set
        {
            if (SetProperty(ref _errorMessage, value ?? string.Empty))
            {
                OnPropertyChanged(nameof(HasError));
            }
        }
    }

    public bool HasError => !string.IsNullOrWhiteSpace(_errorMessage);

    public bool IsPasteCodeOpen
    {
        get => _isPasteCodeOpen;
        private set
        {
            if (SetProperty(ref _isPasteCodeOpen, value))
            {
                NotifyCommandStates();
            }
        }
    }

    public string ShareCodeText
    {
        get => _shareCodeText;
        set => SetProperty(ref _shareCodeText, value ?? string.Empty);
    }

    public bool IsConfirmingClear
    {
        get => _isConfirmingClear;
        private set
        {
            if (SetProperty(ref _isConfirmingClear, value))
            {
                NotifyCommandStates();
            }
        }
    }

    public string SourceLine
    {
        get
        {
            if (_summary is not { } summary)
            {
                return string.Empty;
            }

            string label = (summary.SourceLabel ?? string.Empty).Trim();
            if (label.Length == 0)
            {
                label = FileNameOrEmpty(summary.SourcePath);
            }

            if (label.Length == 0)
            {
                label = string.Equals(summary.SourceKind, "share_code", StringComparison.OrdinalIgnoreCase)
                    ? SharedCodeSourceLabel
                    : DefaultSourceLabel;
            }

            if (summary.SyncedAtUtc == default)
            {
                return label;
            }

            string relative = RelativeTimeFormatter.FormatRelative(summary.SyncedAtUtc, _clock.UtcNow);
            return relative.Length > 0 ? $"{label} \u00B7 {relative}" : label;
        }
    }

    public string BuildLine
    {
        get
        {
            if (_summary is not { } summary)
            {
                return string.Empty;
            }

            var parts = new List<string>(2);
            if (summary.Level > 0)
            {
                parts.Add(string.Create(CultureInfo.InvariantCulture, $"Lv {summary.Level}"));
            }

            string className = (summary.AscendClassName ?? string.Empty).Trim();
            if (className.Length == 0)
            {
                className = (summary.ClassName ?? string.Empty).Trim();
            }

            if (className.Length > 0)
            {
                parts.Add(className);
            }

            return string.Join(" ", parts);
        }
    }

    public string PoolsLine
    {
        get
        {
            if (_summary?.Stats is not { } stats)
            {
                return string.Empty;
            }

            var parts = new List<string>(4);
            AddStat(parts, "Life", stats.Life);
            AddStat(parts, "ES", stats.EnergyShield);
            AddStat(parts, "Mana", stats.Mana);
            AddStat(parts, "Spirit", stats.Spirit);
            return string.Join(" \u00B7 ", parts);
        }
    }

    public string DefencesLine
    {
        get
        {
            if (_summary?.Stats is not { } stats)
            {
                return string.Empty;
            }

            var parts = new List<string>(2);
            string resists = FormatResists(stats);
            if (resists.Length > 0)
            {
                parts.Add(resists);
            }

            double? dps = FirstPositive(stats.CombinedDps, stats.TotalDps, stats.FullDps);
            if (dps is double value)
            {
                parts.Add($"DPS {FormatDps(value)}");
            }

            return string.Join(" \u00B7 ", parts);
        }
    }

    public string CountsLine
    {
        get
        {
            if (_summary is not { } summary)
            {
                return string.Empty;
            }

            var parts = new List<string>(3);
            if (summary.ActiveSkillCount > 0)
            {
                parts.Add(summary.ActiveSkillCount == 1 ? "1 skill" : $"{summary.ActiveSkillCount} skills");
            }

            if (summary.EquippedItemCount > 0)
            {
                parts.Add($"{summary.EquippedItemCount} gear");
            }

            if (summary.AllocatedNodeCount > 0)
            {
                parts.Add(
                    summary.AllocatedNodeCount == 1
                        ? "1 passive"
                        : $"{summary.AllocatedNodeCount} passives");
            }

            return string.Join(" \u00B7 ", parts);
        }
    }

    public AsyncRelayCommand ImportXmlCommand { get; }

    public RelayCommand TogglePasteCodeCommand { get; }

    public AsyncRelayCommand SubmitShareCodeCommand { get; }

    public RelayCommand CancelPasteCodeCommand { get; }

    public AsyncRelayCommand SyncNowCommand { get; }

    public RelayCommand RequestClearCommand { get; }

    public AsyncRelayCommand ConfirmClearCommand { get; }

    public RelayCommand CancelClearCommand { get; }

    public void SetProfile(string profileKey)
    {
        string next = NormalizeProfileKey(profileKey);
        if (string.Equals(_profileKey, next, StringComparison.Ordinal))
        {
            return;
        }

        _profileKey = next;
        OnPropertyChanged(nameof(ProfileKey));
        ResetTransientState();
        LoadSummaryFromService();
    }

    public void UpdateSummary(Pob2BuildSummary? summary)
    {
        if (SetSummary(summary))
        {
            ErrorMessage = string.Empty;
        }
    }

    public void CancelPasteCode()
    {
        IsPasteCodeOpen = false;
        ShareCodeText = string.Empty;
    }

    public void CancelClear()
    {
        IsConfirmingClear = false;
    }

    private async Task ImportXmlAsync()
    {
        if (IsSyncing)
        {
            return;
        }

        string? picked = _pickXmlFile();
        if (string.IsNullOrWhiteSpace(picked))
        {
            return;
        }

        if (_service is null)
        {
            ErrorMessage = MissingServiceMessage;
            return;
        }

        string path = picked!.Trim();
        IsSyncing = true;
        ErrorMessage = string.Empty;
        try
        {
            Pob2SyncResult result = await _service.ImportXmlFileAsync(_profileKey, path).ConfigureAwait(true);
            ApplySyncResult(result);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            ErrorMessage = RelativeTimeFormatter.ErrorText(ex);
        }
        finally
        {
            IsSyncing = false;
        }
    }

    private void TogglePasteCode()
    {
        if (IsSyncing)
        {
            return;
        }

        if (IsPasteCodeOpen)
        {
            CancelPasteCode();
            return;
        }

        IsConfirmingClear = false;
        IsPasteCodeOpen = true;
    }

    private async Task SubmitShareCodeAsync()
    {
        if (IsSyncing)
        {
            return;
        }

        string code = (ShareCodeText ?? string.Empty).Trim();
        if (code.Length == 0)
        {
            ErrorMessage = EmptyShareCodeMessage;
            return;
        }

        if (_service is null)
        {
            ErrorMessage = MissingServiceMessage;
            return;
        }

        IsSyncing = true;
        ErrorMessage = string.Empty;
        try
        {
            Pob2SyncResult result = await _service.ImportShareCodeAsync(_profileKey, code).ConfigureAwait(true);
            if (ApplySyncResult(result))
            {
                IsPasteCodeOpen = false;
                ShareCodeText = string.Empty;
            }
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            ErrorMessage = RelativeTimeFormatter.ErrorText(ex);
        }
        finally
        {
            IsSyncing = false;
        }
    }

    private async Task SyncNowAsync()
    {
        if (IsSyncing)
        {
            return;
        }

        if (_service is null)
        {
            ErrorMessage = MissingServiceMessage;
            return;
        }

        IsSyncing = true;
        ErrorMessage = string.Empty;
        try
        {
            Pob2SyncResult result = await _service.SyncFromConfiguredPathAsync(_profileKey).ConfigureAwait(true);
            ApplySyncResult(result);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            ErrorMessage = RelativeTimeFormatter.ErrorText(ex);
        }
        finally
        {
            IsSyncing = false;
        }
    }

    private void RequestClear()
    {
        if (IsSyncing || !HasSummary)
        {
            return;
        }

        IsPasteCodeOpen = false;
        ShareCodeText = string.Empty;
        IsConfirmingClear = true;
    }

    private async Task ConfirmClearAsync()
    {
        if (IsSyncing || !IsConfirmingClear)
        {
            return;
        }

        if (_service is null)
        {
            IsConfirmingClear = false;
            ErrorMessage = MissingServiceMessage;
            return;
        }

        IsSyncing = true;
        ErrorMessage = string.Empty;
        try
        {
            await _service.ClearAsync(_profileKey).ConfigureAwait(true);
            IsConfirmingClear = false;
            IsPasteCodeOpen = false;
            ShareCodeText = string.Empty;
            SetSummary(null);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            IsConfirmingClear = false;
            ErrorMessage = RelativeTimeFormatter.ErrorText(ex);
        }
        finally
        {
            IsSyncing = false;
        }
    }

    private bool ApplySyncResult(Pob2SyncResult result)
    {
        if (result.Succeeded)
        {
            ErrorMessage = string.Empty;
            if (result.Snapshot is not null)
            {
                SetSummary(result.Snapshot.ToSummary());
            }

            return true;
        }

        ErrorMessage = string.IsNullOrWhiteSpace(result.ErrorMessage)
            ? "Could not sync the PoB2 build."
            : result.ErrorMessage;
        return false;
    }

    private void LoadSummaryFromService()
    {
        if (_service is null)
        {
            SetSummary(null);
            return;
        }

        try
        {
            SetSummary(_service.GetSummary(_profileKey));
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            SetSummary(null);
            ErrorMessage = RelativeTimeFormatter.ErrorText(ex);
        }
    }

    private bool SetSummary(Pob2BuildSummary? summary)
    {
        if (Equals(_summary, summary))
        {
            return false;
        }

        _summary = summary;
        OnPropertyChanged(nameof(Summary));
        OnPropertyChanged(nameof(HasSummary));
        OnPropertyChanged(nameof(IsEmpty));
        OnPropertyChanged(nameof(HasSourcePath));
        OnPropertyChanged(nameof(SourceLine));
        OnPropertyChanged(nameof(BuildLine));
        OnPropertyChanged(nameof(PoolsLine));
        OnPropertyChanged(nameof(DefencesLine));
        OnPropertyChanged(nameof(CountsLine));
        NotifyCommandStates();
        return true;
    }

    private void ResetTransientState()
    {
        IsPasteCodeOpen = false;
        ShareCodeText = string.Empty;
        IsConfirmingClear = false;
        ErrorMessage = string.Empty;
    }

    private void NotifyCommandStates()
    {
        ImportXmlCommand.NotifyCanExecuteChanged();
        TogglePasteCodeCommand.NotifyCanExecuteChanged();
        SubmitShareCodeCommand.NotifyCanExecuteChanged();
        CancelPasteCodeCommand.NotifyCanExecuteChanged();
        SyncNowCommand.NotifyCanExecuteChanged();
        RequestClearCommand.NotifyCanExecuteChanged();
        ConfirmClearCommand.NotifyCanExecuteChanged();
        CancelClearCommand.NotifyCanExecuteChanged();
    }

    private void OnCommandError(Exception exception)
    {
        IsSyncing = false;
        ErrorMessage = RelativeTimeFormatter.ErrorText(exception);
    }

    private static string NormalizeProfileKey(string? profileKey)
    {
        string trimmed = (profileKey ?? string.Empty).Trim();
        return trimmed.Length == 0 ? "poe2" : trimmed;
    }

    private static void AddStat(List<string> parts, string label, double? value)
    {
        if (value is not double actual || !double.IsFinite(actual) || actual <= 0)
        {
            return;
        }

        parts.Add($"{label} {FormatNumber(actual)}");
    }

    private static string FormatResists(Pob2BuildStats stats)
    {
        double? fire = PositiveOrNull(stats.FireResist);
        double? cold = PositiveOrNull(stats.ColdResist);
        double? lightning = PositiveOrNull(stats.LightningResist);
        double? chaos = PositiveOrNull(stats.ChaosResist);
        if (fire is double f && cold is double c && lightning is double l && chaos is double ch)
        {
            return $"F/C/L/Ch {FormatNumber(f)}/{FormatNumber(c)}/{FormatNumber(l)}/{FormatNumber(ch)}%";
        }

        var parts = new List<string>(4);
        AddResist(parts, "Fire", fire);
        AddResist(parts, "Cold", cold);
        AddResist(parts, "Lightning", lightning);
        AddResist(parts, "Chaos", chaos);
        return string.Join(" \u00B7 ", parts);
    }

    private static void AddResist(List<string> parts, string label, double? value)
    {
        if (value is double actual)
        {
            parts.Add($"{label} {FormatNumber(actual)}%");
        }
    }

    private static double? PositiveOrNull(double? value)
    {
        return value is double actual && double.IsFinite(actual) && actual > 0 ? actual : null;
    }

    private static double? FirstPositive(params double?[] values)
    {
        foreach (double? value in values)
        {
            if (PositiveOrNull(value) is double positive)
            {
                return positive;
            }
        }

        return null;
    }

    private static string FormatNumber(double value)
    {
        return value.ToString("#,0.#", CultureInfo.InvariantCulture);
    }

    private static string FormatDps(double value)
    {
        if (value >= 1_000_000)
        {
            return $"{(value / 1_000_000).ToString("0.#", CultureInfo.InvariantCulture)}M";
        }

        if (value >= 1_000)
        {
            return $"{(value / 1_000).ToString("0.#", CultureInfo.InvariantCulture)}k";
        }

        return value.ToString("0.#", CultureInfo.InvariantCulture);
    }

    private static string FileNameOrEmpty(string? path)
    {
        string trimmed = (path ?? string.Empty).Trim();
        if (trimmed.Length == 0)
        {
            return string.Empty;
        }

        try
        {
            return Path.GetFileName(trimmed);
        }
        catch (ArgumentException)
        {
            return string.Empty;
        }
    }

    private static string? PickXmlFileWithDialog()
    {
        var dialog = new OpenFileDialog
        {
            Title = "Import Path of Building 2 XML",
            Filter = "Path of Building 2 XML (*.xml)|*.xml|All files (*.*)|*.*",
            CheckFileExists = true,
            Multiselect = false,
        };
        return dialog.ShowDialog() == true ? dialog.FileName : null;
    }
}

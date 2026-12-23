using System.Globalization;
using System.Windows.Input;
using Backseat.App.Infrastructure;
using Backseat.Core.Contracts;

namespace Backseat.App.ViewModels;

/// <summary>
/// Inline add/edit form state for a PoE2 skill entry. Validation mirrors
/// CharacterView.ts and reports the field to focus on failure.
/// </summary>
public sealed class SkillFormViewModel : ObservableObject
{
    public const int MaxNameLength = 80;
    public const int MinLevel = 1;
    public const int MaxLevel = 100;
    public const int MaxSupports = 6;

    private static readonly string[] KindLabels = ["Active", "Spirit", "Meta"];

    private bool _isOpen;
    private bool _isEditing;
    private string _originalName = "";
    private string _name = "";
    private int _selectedKindIndex;
    private string _levelText = "";
    private string _supportsText = "";

    public SkillFormViewModel(Action? submit = null, Action? cancel = null)
    {
        SubmitCommand = new RelayCommand(() => submit?.Invoke());
        CancelCommand = new RelayCommand(() => cancel?.Invoke());
        OpenAddCommand = new RelayCommand(OpenAdd);
    }

    public IReadOnlyList<string> KindOptions => KindLabels;

    public ICommand SubmitCommand { get; }

    public ICommand CancelCommand { get; }

    public ICommand OpenAddCommand { get; }

    public bool IsOpen
    {
        get => _isOpen;
        private set => SetProperty(ref _isOpen, value);
    }

    public bool IsEditing
    {
        get => _isEditing;
        private set
        {
            if (SetProperty(ref _isEditing, value))
            {
                OnPropertyChanged(nameof(SubmitLabel));
                OnPropertyChanged(nameof(FormLabel));
            }
        }
    }

    public string OriginalName
    {
        get => _originalName;
        private set => SetProperty(ref _originalName, value);
    }

    public string Name
    {
        get => _name;
        set => SetProperty(ref _name, value ?? string.Empty);
    }

    public int SelectedKindIndex
    {
        get => _selectedKindIndex;
        set => SetProperty(ref _selectedKindIndex, Math.Clamp(value, 0, KindLabels.Length - 1));
    }

    public string LevelText
    {
        get => _levelText;
        set => SetProperty(ref _levelText, value ?? string.Empty);
    }

    public string SupportsText
    {
        get => _supportsText;
        set => SetProperty(ref _supportsText, value ?? string.Empty);
    }

    public string SubmitLabel => IsEditing ? "Save" : "Add skill";

    public string FormLabel => IsEditing ? $"Edit {OriginalName}" : "Add skill";

    public void OpenAdd()
    {
        OriginalName = "";
        Name = "";
        SelectedKindIndex = 0;
        LevelText = "";
        SupportsText = "";
        IsEditing = false;
        IsOpen = true;
    }

    public void OpenEdit(SkillView skill)
    {
        ArgumentNullException.ThrowIfNull(skill);
        OriginalName = skill.Name;
        Name = skill.Name;
        SelectedKindIndex = KindToIndex(skill.Kind);
        LevelText = skill.Level.HasValue ? skill.Level.Value.ToString(CultureInfo.InvariantCulture) : "";
        SupportsText = string.Join(", ", skill.Supports);
        IsEditing = true;
        IsOpen = true;
    }

    public void Close()
    {
        IsOpen = false;
        IsEditing = false;
        OriginalName = "";
        Name = "";
        SelectedKindIndex = 0;
        LevelText = "";
        SupportsText = "";
    }

    public string KindWire
    {
        get
        {
            return SelectedKindIndex switch
            {
                1 => "spirit",
                2 => "meta",
                _ => "active",
            };
        }
    }

    public static string KindLabel(string? kind)
    {
        return kind?.Trim().ToLowerInvariant() switch
        {
            "spirit" => "Spirit",
            "meta" => "Meta",
            _ => "Active",
        };
    }

    public bool TryValidate(
        out string name,
        out string kind,
        out int? level,
        out IReadOnlyList<string> supports,
        out string error,
        out string focusField)
    {
        name = CharacterText.CollapseWhitespace(Name);
        kind = KindWire;
        level = null;
        supports = [];
        error = "";
        focusField = "";

        if (name.Length == 0)
        {
            error = "Give the skill a name.";
            focusField = "skill-name";
            return false;
        }

        if (name.Length > MaxNameLength)
        {
            name = name[..MaxNameLength];
        }

        string levelRaw = LevelText.Trim();
        if (levelRaw.Length > 0)
        {
            if (!int.TryParse(levelRaw, NumberStyles.Integer, CultureInfo.InvariantCulture, out int parsed)
                || parsed < MinLevel
                || parsed > MaxLevel)
            {
                error = "Gem level must be between 1 and 100.";
                focusField = "skill-level";
                return false;
            }

            level = parsed;
        }

        var parsedSupports = new List<string>();
        foreach (string part in SupportsText.Split(','))
        {
            string normalized = CharacterText.CollapseWhitespace(part);
            if (normalized.Length > 0)
            {
                parsedSupports.Add(normalized);
            }
        }

        if (parsedSupports.Count > MaxSupports)
        {
            error = "Up to 6 supports per skill.";
            focusField = "skill-supports";
            return false;
        }

        supports = parsedSupports;
        return true;
    }

    private static int KindToIndex(string? kind)
    {
        return kind?.Trim().ToLowerInvariant() switch
        {
            "spirit" => 1,
            "meta" => 2,
            _ => 0,
        };
    }
}

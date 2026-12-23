using System.Windows.Input;
using Backseat.App.Infrastructure;

namespace Backseat.App.ViewModels;

/// <summary>
/// Add form state for one passive section (keystones, notables, or ascendancy).
/// </summary>
public sealed class PassiveFormViewModel : ObservableObject
{
    public const int MaxNameLength = 80;

    private static readonly string[] GroupOptions = ["General", "Weapon Set 1", "Weapon Set 2"];

    private string _name = "";
    private int _selectedWeaponSetIndex;

    public PassiveFormViewModel(string section, Action<PassiveFormViewModel>? submit = null)
    {
        Section = section;
        HasWeaponSet = string.Equals(section, "notables", StringComparison.Ordinal);
        Placeholder = section switch
        {
            "keystones" => "Add keystone",
            "notables" => "Add notable",
            "ascendancy" => "Add ascendancy node",
            _ => "Add node",
        };
        AddCommand = new RelayCommand(() => submit?.Invoke(this));
    }

    public string Section { get; }

    public bool HasWeaponSet { get; }

    public string Placeholder { get; }

    public string FocusField => $"{Section}-name";

    public IReadOnlyList<string> WeaponSetOptions => GroupOptions;

    public ICommand AddCommand { get; }

    public string Name
    {
        get => _name;
        set => SetProperty(ref _name, value ?? string.Empty);
    }

    public int SelectedWeaponSetIndex
    {
        get => _selectedWeaponSetIndex;
        set => SetProperty(ref _selectedWeaponSetIndex, Math.Clamp(value, 0, GroupOptions.Length - 1));
    }

    public int? WeaponSet => HasWeaponSet && SelectedWeaponSetIndex > 0 ? SelectedWeaponSetIndex : null;

    public bool TryTakeName(out string name)
    {
        name = CharacterText.CollapseWhitespace(Name);
        if (name.Length == 0)
        {
            return false;
        }

        if (name.Length > MaxNameLength)
        {
            name = name[..MaxNameLength];
        }

        return true;
    }

    public void Reset()
    {
        Name = "";
        SelectedWeaponSetIndex = 0;
    }
}

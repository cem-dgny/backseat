using System.Globalization;
using System.Windows;
using System.Windows.Data;
using System.Windows.Media;
using Backseat.Core.Contracts;

namespace Backseat.App.Infrastructure;

internal static class ThemeBrushLookup
{
    public static Brush Resolve(string key)
    {
        return Application.Current?.TryFindResource(key) as Brush ?? Brushes.Transparent;
    }
}

public sealed class BoolToVisibilityConverter : IValueConverter
{
    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture)
    {
        bool flag = value is bool boolean && boolean;
        if (IsInverted(parameter))
        {
            flag = !flag;
        }

        return flag ? Visibility.Visible : Visibility.Collapsed;
    }

    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture)
    {
        if (value is not Visibility visibility)
        {
            return Binding.DoNothing;
        }

        bool flag = visibility == Visibility.Visible;
        return IsInverted(parameter) ? !flag : flag;
    }

    private static bool IsInverted(object? parameter)
    {
        return (parameter is bool boolean && boolean)
            || (parameter is string text && string.Equals(text, "Invert", StringComparison.OrdinalIgnoreCase));
    }
}

public sealed class InverseBoolToVisibilityConverter : IValueConverter
{
    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture)
    {
        bool flag = value is bool boolean && boolean;
        return flag ? Visibility.Collapsed : Visibility.Visible;
    }

    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture)
    {
        if (value is not Visibility visibility)
        {
            return Binding.DoNothing;
        }

        return visibility != Visibility.Visible;
    }
}

public sealed class NullOrEmptyToVisibilityConverter : IValueConverter
{
    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture)
    {
        bool isEmpty = value is null
            || (value is string text ? string.IsNullOrWhiteSpace(text) : string.IsNullOrWhiteSpace(value.ToString()));
        if (IsInverted(parameter))
        {
            isEmpty = !isEmpty;
        }

        return isEmpty ? Visibility.Collapsed : Visibility.Visible;
    }

    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture)
    {
        return Binding.DoNothing;
    }

    private static bool IsInverted(object? parameter)
    {
        return (parameter is bool boolean && boolean)
            || (parameter is string text && string.Equals(text, "Invert", StringComparison.OrdinalIgnoreCase));
    }
}

public sealed class UiStateToBrushConverter : IValueConverter
{
    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture)
    {
        UiState? state = value switch
        {
            UiState uiState => uiState,
            string text when Enum.TryParse<UiState>(text, ignoreCase: true, out UiState parsed) => parsed,
            _ => null,
        };

        string key = state switch
        {
            UiState.Starting => "StateStartingBrush",
            UiState.Ready => "StateReadyBrush",
            UiState.Listening => "StateListeningBrush",
            UiState.Thinking => "StateThinkingBrush",
            UiState.Speaking => "StateSpeakingBrush",
            UiState.Error => "StateErrorBrush",
            _ => "TextMutedBrush",
        };

        return ThemeBrushLookup.Resolve(key);
    }

    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture)
    {
        return Binding.DoNothing;
    }
}

public sealed class RarityToBrushConverter : IValueConverter
{
    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture)
    {
        string rarity = value?.ToString()?.Trim().ToLowerInvariant() ?? string.Empty;
        string key = rarity switch
        {
            "magic" => "RarityMagicBrush",
            "rare" => "RarityRareBrush",
            "unique" => "RarityUniqueBrush",
            _ => "RarityNormalBrush",
        };

        return ThemeBrushLookup.Resolve(key);
    }

    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture)
    {
        return Binding.DoNothing;
    }
}

public sealed class StringEqualsConverter : IValueConverter
{
    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture)
    {
        return string.Equals(value?.ToString(), parameter?.ToString(), StringComparison.OrdinalIgnoreCase);
    }

    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture)
    {
        if (value is bool flag && flag)
        {
            return parameter ?? Binding.DoNothing;
        }

        return Binding.DoNothing;
    }
}

public sealed class BoolToStyleConverter : IValueConverter
{
    public Style? TrueStyle { get; set; }

    public Style? FalseStyle { get; set; }

    public object? Convert(object? value, Type targetType, object? parameter, CultureInfo culture)
    {
        return value is bool flag && flag ? TrueStyle : FalseStyle;
    }

    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture)
    {
        return Binding.DoNothing;
    }
}

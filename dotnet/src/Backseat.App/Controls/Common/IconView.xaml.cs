using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace Backseat.App.Controls.Common;

public partial class IconView : UserControl
{
    public static readonly DependencyProperty IconProperty = DependencyProperty.Register(
        nameof(Icon),
        typeof(string),
        typeof(IconView),
        new PropertyMetadata(null, OnIconChanged));

    public static readonly DependencyProperty SizeProperty = DependencyProperty.Register(
        nameof(Size),
        typeof(double),
        typeof(IconView),
        new PropertyMetadata(18d, OnSizeChanged));

    public static readonly DependencyProperty StrokeThicknessProperty = DependencyProperty.Register(
        nameof(StrokeThickness),
        typeof(double),
        typeof(IconView),
        new PropertyMetadata(1.65d));

    public IconView()
    {
        InitializeComponent();
        Loaded += OnLoaded;
    }

    public string? Icon
    {
        get => (string?)GetValue(IconProperty);
        set => SetValue(IconProperty, value);
    }

    public double Size
    {
        get => (double)GetValue(SizeProperty);
        set => SetValue(SizeProperty, value);
    }

    public double StrokeThickness
    {
        get => (double)GetValue(StrokeThicknessProperty);
        set => SetValue(StrokeThicknessProperty, value);
    }

    private static void OnIconChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        ((IconView)d).UpdateGlyph();
    }

    private static void OnSizeChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        var view = (IconView)d;
        double value = (double)e.NewValue;
        if (double.IsNaN(value) || value < 0)
        {
            return;
        }

        view.Width = value;
        view.Height = value;
    }

    private void OnLoaded(object sender, RoutedEventArgs e)
    {
        UpdateGlyph();
    }

    private void UpdateGlyph()
    {
        if (Glyph is null)
        {
            return;
        }

        string? key = Icon;
        if (string.IsNullOrWhiteSpace(key))
        {
            Glyph.Data = null;
            return;
        }

        object? resource = TryFindResource(key) ?? Application.Current?.TryFindResource(key);
        if (resource is null && !key.StartsWith("Icon", StringComparison.Ordinal))
        {
            string prefixed = "Icon" + key;
            resource = TryFindResource(prefixed) ?? Application.Current?.TryFindResource(prefixed);
        }

        if (resource is null && Application.Current is not null)
        {
            resource = FindGeometryCaseInsensitive(Application.Current.Resources, key)
                ?? FindGeometryCaseInsensitive(Application.Current.Resources, "Icon" + key);
        }

        Glyph.Data = resource as Geometry;
    }

    private static Geometry? FindGeometryCaseInsensitive(ResourceDictionary resources, string key)
    {
        foreach (object candidateKey in resources.Keys)
        {
            if (candidateKey is string name
                && string.Equals(name, key, StringComparison.OrdinalIgnoreCase)
                && resources[candidateKey] is Geometry geometry)
            {
                return geometry;
            }
        }

        foreach (ResourceDictionary merged in resources.MergedDictionaries)
        {
            Geometry? nested = FindGeometryCaseInsensitive(merged, key);
            if (nested is not null)
            {
                return nested;
            }
        }

        return null;
    }
}

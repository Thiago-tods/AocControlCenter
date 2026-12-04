using System.Globalization;
using System.Windows;
using System.Windows.Data;
using System.Windows.Controls;

namespace AocControlCenter.App.Views;

/// <summary>Collapses when the string is null or empty.</summary>
public sealed class StringToVisibilityConverter : IValueConverter
{
    /// <inheritdoc />
    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        string.IsNullOrEmpty(value as string) ? Visibility.Collapsed : Visibility.Visible;

    /// <inheritdoc />
    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) => throw new NotSupportedException();
}

/// <summary>True becomes Collapsed, false becomes Visible.</summary>
public sealed class InverseBooleanToVisibilityConverter : IValueConverter
{
    /// <inheritdoc />
    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        value is true ? Visibility.Collapsed : Visibility.Visible;

    /// <inheritdoc />
    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) => throw new NotSupportedException();
}

/// <summary>A card showing an icon, a label and a value (presentation only).</summary>
public partial class StatCard : UserControl
{
    /// <summary>Icon glyph.</summary>
    public static readonly DependencyProperty GlyphProperty = DependencyProperty.Register(nameof(Glyph), typeof(string), typeof(StatCard));
    /// <summary>Caption.</summary>
    public static readonly DependencyProperty LabelProperty = DependencyProperty.Register(nameof(Label), typeof(string), typeof(StatCard));
    /// <summary>Main value.</summary>
    public static readonly DependencyProperty ValueProperty = DependencyProperty.Register(nameof(Value), typeof(string), typeof(StatCard));

    /// <summary>Creates the card.</summary>
    public StatCard() => InitializeComponent();

    /// <summary>Icon glyph.</summary>
    public string? Glyph { get => (string?)GetValue(GlyphProperty); set => SetValue(GlyphProperty, value); }
    /// <summary>Caption.</summary>
    public string? Label { get => (string?)GetValue(LabelProperty); set => SetValue(LabelProperty, value); }
    /// <summary>Main value.</summary>
    public string? Value { get => (string?)GetValue(ValueProperty); set => SetValue(ValueProperty, value); }
}

/// <summary>A small rotating arc used as a loading indicator.</summary>
public partial class Spinner : UserControl
{
    /// <summary>Creates the spinner.</summary>
    public Spinner() => InitializeComponent();
}

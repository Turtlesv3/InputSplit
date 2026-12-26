using System.Globalization;
using System.Windows;
using System.Windows.Data;
using System.Windows.Media;

namespace InputSplit.App.Infrastructure;

internal static class BrushLookup
{
    public static Brush Get(string key) =>
        Application.Current?.TryFindResource(key) as Brush ?? Brushes.Transparent;
}

/// <summary>Maps a semantic tone ("success", "warning", ...) to its theme brush.</summary>
public sealed class ToneToBrushConverter : IValueConverter
{
    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture)
    {
        var tone = value as string ?? "neutral";
        var soft = (parameter as string) == "soft";
        var suffix = soft ? "SoftBrush" : "Brush";
        var name = tone switch
        {
            "accent" => "Accent" + suffix,
            "success" => "Success" + suffix,
            "warning" => "Warning" + suffix,
            "danger" => "Danger" + suffix,
            "info" => "Info" + suffix,
            _ => soft ? "Surface3Brush" : "TextFaintBrush",
        };
        return BrushLookup.Get(name);
    }

    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        Binding.DoNothing;
}

/// <summary>Maps a feature state ("active", "pending", ...) to its brush.</summary>
public sealed class StateToBrushConverter : IValueConverter
{
    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture)
    {
        var state = value as string ?? "off";
        var soft = (parameter as string) == "soft";
        var name = state switch
        {
            "active" => soft ? "SuccessSoftBrush" : "SuccessBrush",
            "pending" => soft ? "InfoSoftBrush" : "InfoBrush",
            "failed" => soft ? "DangerSoftBrush" : "DangerBrush",
            "unsupported" => soft ? "WarningSoftBrush" : "WarningBrush",
            _ => soft ? "Surface3Brush" : "TextFaintBrush",
        };
        return BrushLookup.Get(name);
    }

    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        Binding.DoNothing;
}

public sealed class ValueToWidthConverter : IValueConverter
{
    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture)
    {
        var number = value is double d ? d : System.Convert.ToDouble(value ?? 0, CultureInfo.InvariantCulture);
        var max = parameter is not null
            ? System.Convert.ToDouble(parameter, CultureInfo.InvariantCulture)
            : 100;
        return Math.Clamp(number, 0, 255) / 255.0 * max;
    }

    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        Binding.DoNothing;
}

public sealed class OffsetConverter : IValueConverter
{
    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture)
    {
        var number = value is double d ? d : System.Convert.ToDouble(value ?? 0, CultureInfo.InvariantCulture);
        var offset = parameter is not null ? System.Convert.ToDouble(parameter, CultureInfo.InvariantCulture) : 0;
        return number + offset;
    }

    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        Binding.DoNothing;
}

public sealed class StringNotEmptyToVisibilityConverter : IValueConverter
{
    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        value is string text && text.Length > 0 ? Visibility.Visible : Visibility.Collapsed;

    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        Binding.DoNothing;
}

public sealed class InverseBooleanToVisibilityConverter : IValueConverter
{
    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        value is true ? Visibility.Collapsed : Visibility.Visible;

    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        Binding.DoNothing;
}

public sealed class InverseBooleanConverter : IValueConverter
{
    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        value is not true;

    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        value is not true;
}

public sealed class BoolToOpacityConverter : IValueConverter
{
    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        value is true ? 1.0 : 0.0;

    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        Binding.DoNothing;
}

/// <summary>Picks a column count from "wide,narrow" based on a responsive layout flag.</summary>
public sealed class ColumnsConverter : IValueConverter
{
    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture)
    {
        var narrow = value is true;
        var parts = (parameter as string ?? "4,2").Split(',');
        var token = narrow && parts.Length > 1 ? parts[1] : parts[0];
        return int.TryParse(token.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var columns)
            ? Math.Max(1, columns)
            : 1;
    }

    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        Binding.DoNothing;
}

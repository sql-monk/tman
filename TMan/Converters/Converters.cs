using System.Globalization;
using System.Windows;
using System.Windows.Data;
using System.Windows.Media;
using TMan.Core;

namespace TMan.Converters;

public sealed class BytesConverter : IValueConverter
{
    public object Convert(object value, Type t, object? p, CultureInfo c) => value switch
    {
        long l => l == 0 && p is "blank0" ? "" : Fmt.Bytes(l),
        double d => d == 0 && p is "blank0" ? "" : Fmt.Bytes(d),
        ulong u => Fmt.Bytes(u),
        int i => Fmt.Bytes(i),
        _ => ""
    };
    public object ConvertBack(object v, Type t, object? p, CultureInfo c) => throw new NotSupportedException();
}

/// <summary>Bytes in KB, like the classic Task Manager "Details" tab.</summary>
public sealed class KilobytesConverter : IValueConverter
{
    public object Convert(object value, Type t, object? p, CultureInfo c) =>
        System.Convert.ToDouble(value) is var d ? (d / 1024).ToString("N0", Fmt.Culture) + " К" : "";
    public object ConvertBack(object v, Type t, object? p, CultureInfo c) => throw new NotSupportedException();
}

public sealed class RateConverter : IValueConverter
{
    public object Convert(object value, Type t, object? p, CultureInfo c)
    {
        double d = System.Convert.ToDouble(value);
        return d <= 0 && p is "blank0" ? "" : Fmt.Rate(Math.Max(0, d));
    }
    public object ConvertBack(object v, Type t, object? p, CultureInfo c) => throw new NotSupportedException();
}

public sealed class PercentConverter : IValueConverter
{
    public object Convert(object value, Type t, object? p, CultureInfo c)
    {
        double d = System.Convert.ToDouble(value);
        if (p is "blank0" && d <= 0) return "";
        return d < 10 && d > 0 ? d.ToString("0.0", Fmt.Culture) + "%" : d.ToString("0", Fmt.Culture) + "%";
    }
    public object ConvertBack(object v, Type t, object? p, CultureInfo c) => throw new NotSupportedException();
}

public sealed class NumberConverter : IValueConverter
{
    public object Convert(object value, Type t, object? p, CultureInfo c)
    {
        double d = System.Convert.ToDouble(value);
        if (p is "blank0" && d <= 0) return "";
        return d.ToString("N0", Fmt.Culture);
    }
    public object ConvertBack(object v, Type t, object? p, CultureInfo c) => throw new NotSupportedException();
}

public sealed class CpuTimeConverter : IValueConverter
{
    public object Convert(object value, Type t, object? p, CultureInfo c) => Fmt.CpuTime(System.Convert.ToDouble(value));
    public object ConvertBack(object v, Type t, object? p, CultureInfo c) => throw new NotSupportedException();
}

public sealed class DateConverter : IValueConverter
{
    public object Convert(object value, Type t, object? p, CultureInfo c) => value is DateTime d ? Fmt.Date(d) : "";
    public object ConvertBack(object v, Type t, object? p, CultureInfo c) => throw new NotSupportedException();
}

public sealed class IndentConverter : IValueConverter
{
    public object Convert(object value, Type t, object? p, CultureInfo c) => new Thickness(System.Convert.ToInt32(value) * 14, 0, 0, 0);
    public object ConvertBack(object v, Type t, object? p, CultureInfo c) => throw new NotSupportedException();
}

public sealed class BoolToVisibilityConverter : IValueConverter
{
    public bool Invert { get; set; }
    public object Convert(object value, Type t, object? p, CultureInfo c) =>
        (value is true) ^ Invert ? Visibility.Visible : Visibility.Collapsed;
    public object ConvertBack(object v, Type t, object? p, CultureInfo c) => throw new NotSupportedException();
}

public sealed class NullToVisibilityConverter : IValueConverter
{
    public object Convert(object? value, Type t, object? p, CultureInfo c) =>
        (value == null || value is string { Length: 0 }) ^ (p is "inv") ? Visibility.Collapsed : Visibility.Visible;
    public object ConvertBack(object v, Type t, object? p, CultureInfo c) => throw new NotSupportedException();
}

public sealed class ColorToBrushConverter : IValueConverter
{
    public object Convert(object value, Type t, object? p, CultureInfo c)
    {
        var col = value is Color cc ? cc : Colors.Gray;
        if (p is string s && byte.TryParse(s, out byte a)) col = Color.FromArgb(a, col.R, col.G, col.B);
        var b = new SolidColorBrush(col);
        b.Freeze();
        return b;
    }
    public object ConvertBack(object v, Type t, object? p, CultureInfo c) => throw new NotSupportedException();
}

/// <summary>Heat-map background (like Task Manager): value / scale → yellow-orange intensity.</summary>
public sealed class HeatConverter : IValueConverter
{
    private static readonly SolidColorBrush[] Brushes = Enumerable.Range(0, 11).Select(i =>
    {
        if (i == 0) return new SolidColorBrush(Colors.Transparent);
        var color = i < 7 ? Color.FromRgb(0xFF, 0xC4, 0x3D) : Color.FromRgb(0xFF, 0x8A, 0x3D);
        var b = new SolidColorBrush(Color.FromArgb((byte)(30 + i * 15), color.R, color.G, color.B));
        b.Freeze();
        return b;
    }).ToArray();

    public object Convert(object value, Type t, object? p, CultureInfo c)
    {
        double v = System.Convert.ToDouble(value);
        double scale = double.TryParse(p as string, NumberStyles.Float, CultureInfo.InvariantCulture, out var s) ? s : 100;
        if (v <= 0 || scale <= 0) return Brushes[0];
        // log-ish curve so small values are still visible
        double tt = Math.Clamp(Math.Sqrt(v / scale), 0, 1);
        int idx = (int)Math.Ceiling(tt * 10);
        return Brushes[Math.Clamp(idx, 0, 10)];
    }
    public object ConvertBack(object v, Type t, object? p, CultureInfo c) => throw new NotSupportedException();
}

public sealed class StatusBrushConverter : IValueConverter
{
    private static readonly SolidColorBrush Red = Freeze(Color.FromRgb(0xE0, 0x4A, 0x3F));
    private static readonly SolidColorBrush Gray = Freeze(Color.FromRgb(0x8A, 0x8A, 0x8A));
    private static readonly SolidColorBrush Green = Freeze(Color.FromRgb(0x3F, 0xA9, 0x4B));

    private static SolidColorBrush Freeze(Color c) { var b = new SolidColorBrush(c); b.Freeze(); return b; }

    public object Convert(object value, Type t, object? p, CultureInfo c) => (value as string) switch
    {
        "Не відповідає" or "Файл не знайдено" => Red,
        "Призупинено" or "Зупинено" or "Вимкнено" => Gray,
        "Працює" or "Увімкнено" => Green,
        string s when s.StartsWith("Вимкнено") => Gray,
        _ => DependencyProperty.UnsetValue
    };
    public object ConvertBack(object v, Type t, object? p, CultureInfo c) => throw new NotSupportedException();
}

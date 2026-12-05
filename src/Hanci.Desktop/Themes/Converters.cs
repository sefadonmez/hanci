using System.Globalization;
using System.Windows;
using System.Windows.Data;
using System.Windows.Media;
using Hanci.Contracts;

namespace Hanci.Desktop.Themes;

public sealed class BoolToVisibilityConverter : IValueConverter
{
    public bool Invert { get; set; }
    public object Convert(object? value, Type t, object? p, CultureInfo c) =>
        (value is true) ^ Invert ? Visibility.Visible : Visibility.Collapsed;
    public object ConvertBack(object? value, Type t, object? p, CultureInfo c) => value is Visibility.Visible ^ Invert;
}

/// <summary>Null / boş metin / 0 sayı → gizli.</summary>
public sealed class HasValueToVisibilityConverter : IValueConverter
{
    public bool Invert { get; set; }
    public object Convert(object? value, Type t, object? p, CultureInfo c)
    {
        var has = value switch
        {
            null => false,
            string s => s.Length > 0,
            int i => i != 0,
            decimal d => d != 0,
            System.Collections.ICollection col => col.Count > 0,
            _ => true,
        };
        return has ^ Invert ? Visibility.Visible : Visibility.Collapsed;
    }
    public object ConvertBack(object? value, Type t, object? p, CultureInfo c) => throw new NotSupportedException();
}

public sealed class TableStateToBrushConverter : IValueConverter
{
    public bool Border { get; set; }
    public object Convert(object? value, Type t, object? p, CultureInfo c)
    {
        var key = (value as TableStateDto? ?? TableStateDto.Free) switch
        {
            TableStateDto.Occupied => "TableOccupied",
            TableStateDto.BillRequested => "TableBill",
            _ => "TableFree",
        };
        return Application.Current.FindResource(key + (Border ? "BorderBrush" : "Brush"));
    }
    public object ConvertBack(object? value, Type t, object? p, CultureInfo c) => throw new NotSupportedException();
}

/// <summary>"#E67E22" gibi renk metnini fırçaya çevirir; boşsa varsayılan.</summary>
public sealed class ColorStringToBrushConverter : IValueConverter
{
    private static readonly BrushConverter Converter = new();
    public object Convert(object? value, Type t, object? p, CultureInfo c)
    {
        if (value is string { Length: > 0 } s)
        {
            try { return (Brush)Converter.ConvertFromInvariantString(s)!; }
            catch (FormatException) { }
        }
        return Application.Current.FindResource("PrimaryBrush");
    }
    public object ConvertBack(object? value, Type t, object? p, CultureInfo c) => throw new NotSupportedException();
}

public sealed class MoneyConverter : IValueConverter
{
    private static readonly CultureInfo Tr = CultureInfo.GetCultureInfo("tr-TR");
    public object Convert(object? value, Type t, object? p, CultureInfo c) => value switch
    {
        decimal d => d.ToString("N2", Tr) + " ₺",
        null => "",
        _ => value.ToString() ?? "",
    };
    public object ConvertBack(object? value, Type t, object? p, CultureInfo c) => throw new NotSupportedException();
}

/// <summary>Açılış zamanından bu yana geçen süre: "45 dk", "1 sa 20 dk".</summary>
public sealed class ElapsedConverter : IValueConverter
{
    public object Convert(object? value, Type t, object? p, CultureInfo c)
    {
        if (value is not DateTimeOffset at) return "";
        var span = DateTimeOffset.UtcNow - at;
        if (span.TotalMinutes < 1) return "yeni";
        return span.TotalHours >= 1 ? $"{(int)span.TotalHours} sa {span.Minutes} dk" : $"{(int)span.TotalMinutes} dk";
    }
    public object ConvertBack(object? value, Type t, object? p, CultureInfo c) => throw new NotSupportedException();
}

public sealed class LocalTimeConverter : IValueConverter
{
    public object Convert(object? value, Type t, object? p, CultureInfo c) => value switch
    {
        DateTimeOffset d => d.ToLocalTime().ToString(p as string ?? "dd.MM.yyyy HH:mm", CultureInfo.GetCultureInfo("tr-TR")),
        _ => "",
    };
    public object ConvertBack(object? value, Type t, object? p, CultureInfo c) => throw new NotSupportedException();
}

/// <summary>true ↔ false (iki seçenekli radyo düğmeleri için).</summary>
public sealed class InvertBoolConverter : IValueConverter
{
    public object Convert(object? value, Type t, object? p, CultureInfo c) => value is not true;
    public object ConvertBack(object? value, Type t, object? p, CultureInfo c) => value is not true;
}

/// <summary>
/// DataGrid sütunları görsel ağaçta olmadığı için sayfanın DataContext'ine bağlanamaz.
/// Kaynaklara konan bu nesne DataContext'i taşır: Visibility="{Binding Data.X, Source={StaticResource Proxy}}".
/// </summary>
public sealed class BindingProxy : Freezable
{
    public static readonly DependencyProperty DataProperty = DependencyProperty.Register(nameof(Data), typeof(object), typeof(BindingProxy));
    public object? Data { get => GetValue(DataProperty); set => SetValue(DataProperty, value); }
    protected override Freezable CreateInstanceCore() => new BindingProxy();
}

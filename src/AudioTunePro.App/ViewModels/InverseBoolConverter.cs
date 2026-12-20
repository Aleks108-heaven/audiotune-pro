using System.Globalization;
using System.Windows.Data;

namespace AudioTunePro.App.ViewModels;

/// <summary>true → false and back (e.g. a button that must not take clicks while its popover is open).</summary>
public sealed class InverseBoolConverter : IValueConverter
{
    public static readonly InverseBoolConverter Instance = new();

    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture) => value is not true;

    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) => value is not true;
}

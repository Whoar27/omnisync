using System.Globalization;
using System.Windows;
using System.Windows.Data;

namespace OmniSync.App;

/// <summary>Muestra o marca un elemento cuando el valor coincide con el parámetro.</summary>
public sealed class EqualsConverter : IValueConverter
{
    public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
    {
        var equal = string.Equals(value?.ToString(), parameter as string, StringComparison.Ordinal);
        return targetType == typeof(Visibility) ? (equal ? Visibility.Visible : Visibility.Collapsed) : equal;
    }

    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) =>
        Binding.DoNothing;
}

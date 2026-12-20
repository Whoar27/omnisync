using System.Globalization;
using System.Windows.Data;

namespace OmniSync.App;

/// <summary>La primera letra de un nombre, en mayúscula, para el círculo de cada persona.</summary>
public sealed class InitialConverter : IValueConverter
{
    public object Convert(object value, Type targetType, object parameter, CultureInfo culture) =>
        value is string { Length: > 0 } text ? text[..1].ToUpper(culture) : "?";

    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) =>
        Binding.DoNothing;
}

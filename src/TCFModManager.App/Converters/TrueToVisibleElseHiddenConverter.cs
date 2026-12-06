using System.Globalization;
using System.Windows;
using System.Windows.Data;

namespace TCFModManager.App.Converters;

// Shows an element when the bound value is true and hides it otherwise, keeping its space.
public sealed class TrueToVisibleElseHiddenConverter : IValueConverter
{
    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        value is true ? Visibility.Visible : Visibility.Hidden;

    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        throw new NotSupportedException();
}

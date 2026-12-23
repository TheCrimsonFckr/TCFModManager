using System.Globalization;
using System.Windows;
using System.Windows.Data;
using TCFModManager.Core.SpModApi;

namespace TCFModManager.App.Converters;

public sealed class PictureToVisibilityConverter : IValueConverter
{
    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        SpModPictures.CanLoad(value as string) ? Visibility.Visible : Visibility.Collapsed;

    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        throw new NotSupportedException();
}

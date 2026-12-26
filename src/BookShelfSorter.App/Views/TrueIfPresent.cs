using System.Globalization;
using System.Windows.Data;

namespace BookShelfSorter.App.Views;

/// <summary>값이 있으면 true.</summary>
public sealed class TrueIfPresent : IValueConverter
{
    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture) => value is not null;

    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) => throw new NotSupportedException();
}

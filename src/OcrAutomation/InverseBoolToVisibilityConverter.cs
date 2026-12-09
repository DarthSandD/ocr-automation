using System.Globalization;
using System.Windows;
using System.Windows.Data;

namespace OcrAutomation;

/// <summary>Shows an element when a bool is false: the empty-state hint for a
/// pane, e.g. "No text yet" when the TEXT pane has nothing in it.</summary>
public class InverseBoolToVisibilityConverter : IValueConverter
{
    public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
    {
        if (value is bool boolValue)
        {
            return boolValue ? Visibility.Collapsed : Visibility.Visible;
        }
        return Visibility.Visible;
    }

    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture)
    {
        if (value is Visibility visibility)
        {
            return visibility != Visibility.Visible;
        }
        return false;
    }
}

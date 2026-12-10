using System.Globalization;
using System.Windows;
using System.Windows.Data;

namespace Sts2Launcher.App;

/// <summary>Visible when the bound number equals the converter parameter (used for the first-run guide's pages).</summary>
public sealed class StepVisibilityConverter : IValueConverter
{
    public object Convert(object value, Type targetType, object parameter, CultureInfo culture) =>
        value is int step && int.TryParse(parameter as string, NumberStyles.Integer, CultureInfo.InvariantCulture, out int wanted) && step == wanted
            ? Visibility.Visible
            : Visibility.Collapsed;

    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) => Binding.DoNothing;
}

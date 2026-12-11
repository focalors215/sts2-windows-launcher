using System.Globalization;
using Avalonia.Data;
using Avalonia.Data.Converters;

namespace Sts2Launcher.App;

/// <summary>True when the bound number equals the converter parameter (used for the first-run guide's pages).</summary>
public sealed class StepIsConverter : IValueConverter
{
    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        value is int step && int.TryParse(parameter as string, NumberStyles.Integer, CultureInfo.InvariantCulture, out int wanted) && step == wanted;

    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) => BindingOperations.DoNothing;
}

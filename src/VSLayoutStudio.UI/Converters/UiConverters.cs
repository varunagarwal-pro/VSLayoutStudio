using System.Globalization;
using System.Windows;
using System.Windows.Data;
using System.Windows.Media;
using VSLayoutStudio.Core.Models;

namespace VSLayoutStudio.UI.Converters;

public sealed class EqualityToVisibilityConverter : IValueConverter
{
    public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
    {
        if (value is null || parameter is null) return Visibility.Collapsed;
        return string.Equals(value.ToString(), parameter.ToString(), StringComparison.OrdinalIgnoreCase)
            ? Visibility.Visible
            : Visibility.Collapsed;
    }

    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) =>
        Binding.DoNothing;
}

public sealed class EqualityToBoolConverter : IValueConverter
{
    public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
    {
        if (value is null || parameter is null) return false;
        return string.Equals(value.ToString(), parameter.ToString(), StringComparison.OrdinalIgnoreCase);
    }

    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture)
    {
        if (value is true && parameter is not null && int.TryParse(parameter.ToString(), out var index))
        {
            return index;
        }
        return Binding.DoNothing;
    }
}

public sealed class PositiveCountToVisibilityConverter : IValueConverter
{
    public object Convert(object value, Type targetType, object parameter, CultureInfo culture) =>
        value is int count && count > 0 ? Visibility.Visible : Visibility.Collapsed;

    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) =>
        Binding.DoNothing;
}

public sealed class BoolToVisibilityConverter : IValueConverter
{
    public object Convert(object value, Type targetType, object parameter, CultureInfo culture) =>
        value is true ? Visibility.Visible : Visibility.Collapsed;

    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) =>
        Binding.DoNothing;
}

public sealed class BoolToHealthBrushConverter : IValueConverter
{
    public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
    {
        var key = value is true ? "SuccessBrush" : "DangerBrush";
        return Application.Current?.TryFindResource(key) as Brush ?? Brushes.Gray;
    }

    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) =>
        Binding.DoNothing;
}

public sealed class LogLevelToBrushConverter : IValueConverter
{
    private static readonly SolidColorBrush InfoBrush = CreateFrozen("#94A3B8");
    private static readonly SolidColorBrush SuccessBrush = CreateFrozen("#34D399");
    private static readonly SolidColorBrush WarningBrush = CreateFrozen("#FBBF24");
    private static readonly SolidColorBrush ErrorBrush = CreateFrozen("#FB7185");
    private static readonly SolidColorBrush VsBrush = CreateFrozen("#38BDF8");
    private static readonly SolidColorBrush DebugBrush = CreateFrozen("#64748B");

    public object Convert(object value, Type targetType, object parameter, CultureInfo culture) =>
        value is StudioLogLevel level
            ? level switch
            {
                StudioLogLevel.Success => SuccessBrush,
                StudioLogLevel.Warning => WarningBrush,
                StudioLogLevel.Error => ErrorBrush,
                StudioLogLevel.Bootstrapper => VsBrush,
                StudioLogLevel.Debug => DebugBrush,
                _ => InfoBrush
            }
            : InfoBrush;

    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) =>
        Binding.DoNothing;

    private static SolidColorBrush CreateFrozen(string hex)
    {
        var brush = (SolidColorBrush)new BrushConverter().ConvertFromString(hex)!;
        brush.Freeze();
        return brush;
    }
}

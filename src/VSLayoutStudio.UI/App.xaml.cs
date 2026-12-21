using System.Windows;

namespace VSLayoutStudio.UI;

public partial class App : Application
{
    public static void ApplyTheme(string themeMode)
    {
        var isLight = string.Equals(themeMode, "Light", StringComparison.OrdinalIgnoreCase);
        var themeUri = new Uri(isLight ? "Themes/LightTheme.xaml" : "Themes/DarkTheme.xaml", UriKind.Relative);

        if (Current?.Resources.MergedDictionaries is { Count: > 0 } dicts)
        {
            dicts[0] = new ResourceDictionary { Source = themeUri };
        }
    }
}

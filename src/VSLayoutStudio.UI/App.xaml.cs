using System.Windows;
using System.Windows.Threading;
using VSLayoutStudio.Core.Operations;

namespace VSLayoutStudio.UI;

public partial class App : Application
{
    private const string DarkThemePackUri = "pack://application:,,,/VSLayoutStudio;component/Themes/DarkTheme.xaml";
    private const string LightThemePackUri = "pack://application:,,,/VSLayoutStudio;component/Themes/LightTheme.xaml";

    protected override void OnStartup(StartupEventArgs e)
    {
        DispatcherUnhandledException += OnDispatcherUnhandledException;
        base.OnStartup(e);
    }

    private static void OnDispatcherUnhandledException(object sender, DispatcherUnhandledExceptionEventArgs e)
    {
        var logPath = CrashLogger.WriteCrashLog("App.DispatcherUnhandledException", e.Exception);
        Program.ShowNativeCrashDialog(e.Exception, logPath);
        e.Handled = true;
        Current?.Shutdown(1);
    }

    public static void ApplyTheme(string themeMode)
    {
        var isLight = string.Equals(themeMode, "Light", StringComparison.OrdinalIgnoreCase);
        var targetUri = new Uri(isLight ? LightThemePackUri : DarkThemePackUri, UriKind.Absolute);

        if (Current?.Resources.MergedDictionaries is not { Count: > 0 } dicts)
        {
            return;
        }

        // Skip redundant swap if the requested theme dictionary is already active.
        var currentSource = dicts[0].Source?.OriginalString;
        if (!string.IsNullOrWhiteSpace(currentSource) &&
            currentSource.EndsWith(isLight ? "LightTheme.xaml" : "DarkTheme.xaml", StringComparison.OrdinalIgnoreCase))
        {
            return;
        }

        try
        {
            dicts[0] = new ResourceDictionary { Source = targetUri };
        }
        catch (Exception ex)
        {
            _ = CrashLogger.WriteCrashLog("App.ApplyTheme", ex, additionalContext: $"TargetUri={targetUri}");
        }
    }
}

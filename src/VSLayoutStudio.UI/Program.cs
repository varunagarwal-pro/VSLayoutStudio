using System.Runtime.InteropServices;
using VSLayoutStudio.Core.Operations;

namespace VSLayoutStudio.UI;

public static partial class Program
{
    private const int AttachParentProcess = -1;
    private const uint MbOk = 0x00000000;
    private const uint MbIconError = 0x00000010;

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool AttachConsole(int dwProcessId);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool AllocConsole();

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern int MessageBoxW(IntPtr hWnd, string lpText, string lpCaption, uint uType);

    [STAThread]
    public static int Main(string[] args)
    {
        RegisterGlobalCrashHandlers(args);

        var isCliMode = false;
        try
        {
            var cliOptions = CliArgumentParser.Parse(args);
            isCliMode = cliOptions.IsCliMode;

            if (cliOptions.IsCliMode)
            {
                if (!AttachConsole(AttachParentProcess))
                {
                    AllocConsole();
                }

                // Run headless CLI mode cleanly on a non-UI thread pool context.
                return Task.Run(() => CliRunner.RunAsync(cliOptions)).GetAwaiter().GetResult();
            }

            var app = new App();
            app.InitializeComponent();
            return app.Run();
        }
        catch (Exception ex)
        {
            var logPath = CrashLogger.WriteCrashLog("Program.Main", ex, args);
            if (isCliMode)
            {
                Console.Error.WriteLine($"[FATAL] VSLayout Studio crashed: {ex.Message}");
                Console.Error.WriteLine($"[FATAL] Crash log written to: {logPath}");
            }
            else
            {
                ShowNativeCrashDialog(ex, logPath);
            }
            return 1;
        }
    }

    private static void RegisterGlobalCrashHandlers(string[] args)
    {
        AppDomain.CurrentDomain.UnhandledException += (_, e) =>
        {
            if (e.ExceptionObject is Exception ex)
            {
                var logPath = CrashLogger.WriteCrashLog(
                    "AppDomain.UnhandledException",
                    ex,
                    args,
                    $"IsTerminating={e.IsTerminating}");
                if (e.IsTerminating)
                {
                    ShowNativeCrashDialog(ex, logPath);
                }
            }
        };

        TaskScheduler.UnobservedTaskException += (_, e) =>
        {
            _ = CrashLogger.WriteCrashLog("TaskScheduler.UnobservedTaskException", e.Exception, args);
            e.SetObserved();
        };
    }

    internal static void ShowNativeCrashDialog(Exception ex, string logPath)
    {
        try
        {
            var root = ex.GetBaseException();
            var message =
                $"VSLayout Studio encountered an unexpected error and could not continue.\n\n" +
                $"Error: {root.GetType().Name}: {root.Message}\n\n" +
                $"A full crash report has been saved to:\n{logPath}";
            _ = MessageBoxW(IntPtr.Zero, message, "VSLayout Studio — Crash Report", MbOk | MbIconError);
        }
        catch
        {
            // Never throw from a crash reporter.
        }
    }
}

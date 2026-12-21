using System.Runtime.InteropServices;
using VSLayoutStudio.Core.Operations;

namespace VSLayoutStudio.UI;

public static partial class Program
{
    private const int AttachParentProcess = -1;

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool AttachConsole(int dwProcessId);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool AllocConsole();

    [STAThread]
    public static int Main(string[] args)
    {
        var cliOptions = CliArgumentParser.Parse(args);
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
}

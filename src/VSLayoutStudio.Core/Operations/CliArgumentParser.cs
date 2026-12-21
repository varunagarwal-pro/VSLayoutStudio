using VSLayoutStudio.Core.Models;

namespace VSLayoutStudio.Core.Operations;

public static class CliArgumentParser
{
    public static CliOptions Parse(string[] args)
    {
        if (args is null || args.Length == 0)
        {
            return new CliOptions(
                IsCliMode: false,
                ShowHelp: false,
                AutoUpdate: false,
                Clean: false,
                Verify: false,
                Fix: false,
                GenerateOfflineKit: false,
                Silent: false,
                LayoutPath: null,
                ChannelKey: null,
                Edition: VsEdition.Enterprise,
                ImportBatPath: null,
                ConfigPath: null);
        }

        var showHelp = false;
        var autoUpdate = false;
        var clean = false;
        var verify = false;
        var fix = false;
        var generateKit = false;
        var silent = false;
        string? layoutPath = null;
        string? channelKey = null;
        var edition = VsEdition.Enterprise;
        string? importBatPath = null;
        string? configPath = null;

        for (var i = 0; i < args.Length; i++)
        {
            switch (args[i].ToLowerInvariant())
            {
                case "--help" or "-h" or "/?":
                    showHelp = true;
                    break;
                case "--auto-update":
                    autoUpdate = true;
                    break;
                case "--clean":
                    clean = true;
                    break;
                case "--verify":
                    verify = true;
                    break;
                case "--fix":
                    fix = true;
                    break;
                case "--generate-kit":
                    generateKit = true;
                    break;
                case "--silent" or "--passive":
                    silent = true;
                    break;
                case "--layout" when i + 1 < args.Length:
                    layoutPath = args[++i];
                    break;
                case "--channel" when i + 1 < args.Length:
                    channelKey = args[++i];
                    break;
                case "--edition" when i + 1 < args.Length:
                    if (Enum.TryParse<VsEdition>(args[++i], ignoreCase: true, out var parsedEdition))
                    {
                        edition = parsedEdition;
                    }
                    break;
                case "--import-bat" when i + 1 < args.Length:
                    importBatPath = args[++i];
                    break;
                case "--config" when i + 1 < args.Length:
                    configPath = args[++i];
                    break;
            }
        }

        var isCliMode = showHelp || autoUpdate || clean || verify || fix || generateKit;

        return new CliOptions(
            IsCliMode: isCliMode,
            ShowHelp: showHelp,
            AutoUpdate: autoUpdate,
            Clean: clean,
            Verify: verify,
            Fix: fix,
            GenerateOfflineKit: generateKit,
            Silent: silent,
            LayoutPath: layoutPath,
            ChannelKey: channelKey,
            Edition: edition,
            ImportBatPath: importBatPath,
            ConfigPath: configPath);
    }

    public static string GetHelpText() => """
        VSLayout Studio v0.14.3+20261221 — 64-Bit Visual Studio Offline Layout Manager
        
        Usage:
          VSLayoutStudio.exe                       Launch the sleek Fluent WPF GUI
          VSLayoutStudio.exe [options]             Run in headless CLI / Task Scheduler mode
        
        Options:
          --layout <dir>         Target offline layout directory (< 80 characters)
          --channel <key>        Channel key or ID (auto, vs2026-stable, vs2022-release, etc.)
          --edition <name>       Enterprise | Professional | Community | BuildTools (default: Enterprise)
          --import-bat <file>    Import workloads/components from a legacy Download.bat and auto-migrate drift
          --config <file>        Use an existing .vsconfig file
          --auto-update          Refresh bootstrapper, snapshot configs, and update layout
          --clean                Run official Microsoft --clean across all Archive\<GUID>\Catalog.json files
          --verify               Verify layout payload integrity (--verify)
          --fix                  Automatically repair missing or corrupt payloads (--fix)
          --generate-kit         Sync response.json and generate Offline-Install.cmd + Install-Certificates.ps1
          --silent               Run unattended (--passive bootstrapper mode)
          --help, -h             Show this help message
        
        Example (Patch Tuesday Task Scheduler):
          VSLayoutStudio.exe --layout "D:\Download\Visual" --auto-update --clean --verify --fix --generate-kit --silent
        """;
}

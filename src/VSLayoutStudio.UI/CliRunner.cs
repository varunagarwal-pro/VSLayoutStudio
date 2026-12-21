using System.Collections.Immutable;
using System.IO;
using System.Threading.Channels;
using VSLayoutStudio.Core.Concurrency;
using VSLayoutStudio.Core.Models;
using VSLayoutStudio.Core.Network;
using VSLayoutStudio.Core.Operations;
using VSLayoutStudio.Core.Parsing;

namespace VSLayoutStudio.UI;

public static class CliRunner
{
    public static async Task<int> RunAsync(CliOptions cli, CancellationToken cancellationToken = default)
    {
        if (cli.ShowHelp)
        {
            Console.WriteLine(CliArgumentParser.GetHelpText());
            return 0;
        }

        var settingsPath = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "VSLayoutStudio",
            "settings.json");
        var settings = VsConfigSerializer.LoadSettings(settingsPath);

        var layoutPath = !string.IsNullOrWhiteSpace(cli.LayoutPath)
            ? cli.LayoutPath
            : settings.DefaultLayoutPath;

        Console.WriteLine($"VSLayout Studio v0.14.1+20261221 — Headless Automation Mode");
        Console.WriteLine($"Target Layout: {layoutPath}");

        using var httpClient = ResilientHttpClientFactory.Create(settings.Proxy);
        using var lockManager = new LayoutLockManager();

        var inspector = new LayoutInspector();
        var manifestService = new ManifestService();
        var bootstrapperService = new BootstrapperService();
        var snapshotService = new ConfigSnapshotService();
        var processRunner = new ProcessRunner();
        var offlineKitService = new OfflineDeploymentKitService();
        var pipeline = new LayoutPipelineService(
            lockManager,
            bootstrapperService,
            snapshotService,
            processRunner,
            offlineKitService);

        var localState = await inspector.InspectAsync(layoutPath, cancellationToken).ConfigureAwait(false);
        var effectiveChannel = !string.IsNullOrWhiteSpace(cli.ChannelKey) && !cli.ChannelKey.Equals("auto", StringComparison.OrdinalIgnoreCase)
            ? OfficialVsChannels.FindByChannelIdOrDefault(cli.ChannelKey)
            : OfficialVsChannels.FindByChannelIdOrDefault(localState.DetectedChannelId);

        var edition = localState.DetectedEdition ?? cli.Edition;
        var components = localState.ConfiguredComponentIds;
        var languages = localState.ConfiguredLanguages.IsEmpty ? settings.SelectedLanguages : localState.ConfiguredLanguages;
        var includeRec = settings.IncludeRecommended;
        var includeOpt = settings.IncludeOptional;
        var arch = settings.Architecture;

        if (!string.IsNullOrWhiteSpace(cli.ImportBatPath) && File.Exists(cli.ImportBatPath))
        {
            Console.WriteLine($"Importing legacy script: {cli.ImportBatPath}");
            var parsed = BatchScriptParser.ParseFile(cli.ImportBatPath);
            components = parsed.ComponentIds;
            languages = parsed.Languages;
            includeRec = parsed.IncludeRecommended;
            includeOpt = parsed.IncludeOptional;
            arch = parsed.Architecture;
            edition = parsed.DetectedEdition;
        }
        else if (!string.IsNullOrWhiteSpace(cli.ConfigPath) && File.Exists(cli.ConfigPath))
        {
            components = VsConfigSerializer.ReadVsConfigComponents(cli.ConfigPath);
        }

        // Auto-migrate drifted/removed IDs against live catalog before updating
        if (!components.IsEmpty && cli.AutoUpdate)
        {
            Console.WriteLine($"Fetching live Microsoft catalog for {effectiveChannel.DisplayName}...");
            var liveCatalog = await manifestService.FetchLiveCatalogAsync(httpClient, effectiveChannel, cancellationToken: cancellationToken)
                .ConfigureAwait(false);
            var report = MigrationResolver.Analyze(components, liveCatalog, includeRec, includeOpt);
            if (report.HasActionableIssues || report.RedundantCount > 0)
            {
                Console.WriteLine($"Migration Resolver: {report.ValidCount} valid, {report.DriftedCount} drifted, {report.RemovedCount} removed, {report.RedundantCount} redundant. Applying auto-migration...");
                components = MigrationResolver.ApplyAutoMigration(report, stripRedundant: true, removeOutOfSupport: true);
            }
        }

        var logChannel = Channel.CreateBounded<LogEntry>(new BoundedChannelOptions(2048)
        {
            SingleReader = true,
            FullMode = BoundedChannelFullMode.DropOldest
        });

        var logConsumer = Task.Run(async () =>
        {
            await foreach (var entry in logChannel.Reader.ReadAllAsync(cancellationToken).ConfigureAwait(false))
            {
                Console.WriteLine($"[{entry.TimestampUtc:HH:mm:ss}] [{entry.Level}] [{entry.Source}] {entry.Message}");
            }
        }, cancellationToken);

        try
        {
            var options = new PipelineOptions(
                LayoutPath: layoutPath,
                Channel: effectiveChannel,
                Edition: edition,
                ComponentIds: components,
                Languages: languages.IsEmpty ? ["en-US"] : languages,
                IncludeRecommended: includeRec,
                IncludeOptional: includeOpt,
                Architecture: arch,
                RefreshBootstrapper: cli.AutoUpdate,
                CreateConfigSnapshot: cli.AutoUpdate || cli.Clean,
                RunLayoutUpdate: cli.AutoUpdate,
                KeepLayoutVersion: false,
                RunOfficialClean: cli.Clean,
                RunVerify: cli.Verify,
                RunFixOnVerifyFailure: cli.Fix,
                SyncResponseJsonAndOfflineKit: cli.GenerateOfflineKit,
                PassiveMode: cli.Silent);

            var result = await pipeline.ExecuteAsync(httpClient, options, logChannel.Writer, cancellationToken: cancellationToken)
                .ConfigureAwait(false);

            logChannel.Writer.Complete();
            await logConsumer.ConfigureAwait(false);

            Console.WriteLine();
            Console.WriteLine($"Result: {(result.Succeeded ? "SUCCESS" : "FAILED")} (Exit Code {result.FinalExitCode})");
            Console.WriteLine(result.Summary);
            if (!result.Succeeded)
            {
                Console.WriteLine($"Remediation: {result.ExitCodeDetails.Remediation}");
            }

            return result.FinalExitCode;
        }
        catch (Exception ex)
        {
            logChannel.Writer.TryComplete();
            Console.Error.WriteLine($"[FATAL] {ex.Message}");
            return 1;
        }
    }
}

using System.Diagnostics;
using System.Threading.Channels;
using VSLayoutStudio.Core.Concurrency;
using VSLayoutStudio.Core.Models;
using VSLayoutStudio.Core.Network;
using VSLayoutStudio.Core.Parsing;

namespace VSLayoutStudio.Core.Operations;

/// <summary>
/// Orchestrates the complete Visual Studio offline layout lifecycle under strict
/// two-level locking (in-process SemaphoreSlim + cross-process named Mutex):
/// Bootstrapper Refresh (respecting KeepLayoutVersion) -> Config + Catalog Snapshot ->
/// Layout Create/Update -> Official --clean (Archive\GUID + old_catalogs\) -> --verify / --fix -> Offline Kit.
/// </summary>
public sealed class LayoutPipelineService(
    LayoutLockManager lockManager,
    BootstrapperService bootstrapperService,
    ConfigSnapshotService snapshotService,
    ProcessRunner processRunner,
    OfflineDeploymentKitService offlineKitService)
{
    public async Task<PipelineResult> ExecuteAsync(
        HttpClient httpClient,
        PipelineOptions options,
        ChannelWriter<LogEntry>? logWriter,
        IProgress<(int Percent, string Stage)>? progress = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(httpClient);
        ArgumentNullException.ThrowIfNull(options);

        var sw = Stopwatch.StartNew();

        if (options.LayoutPath.Trim().Length >= LayoutInspector.MaxRecommendedPathLength)
        {
            var errInfo = DiagnosticsService.DecodeExitCode(8004);
            Emit(logWriter, StudioLogLevel.Error, "Preflight",
                $"Layout path '{options.LayoutPath}' is {options.LayoutPath.Length} characters (Microsoft requires < 80).");
            return new PipelineResult(false, 8004, errInfo, 0, 0, sw.Elapsed, errInfo.Description);
        }

        await using var lease = await lockManager.AcquireAsync(
            options.LayoutPath,
            TimeSpan.FromSeconds(30),
            cancellationToken).ConfigureAwait(false);

        Directory.CreateDirectory(options.LayoutPath);

        var (bytesBefore, _) = await LayoutInspector.ComputeDirectorySizeParallelAsync(options.LayoutPath, cancellationToken)
            .ConfigureAwait(false);

        // Step 1: Ensure latest evergreen bootstrapper (respecting KeepLayoutVersion so existing version stays pinned)
        progress?.Report((10, "Checking evergreen bootstrapper..."));
        var bootstrapperPath = Path.Combine(
            options.LayoutPath,
            options.Channel.GetBootstrapperFileName(options.Edition));

        var reuseLocalForKeepVersion = options.KeepLayoutVersion && File.Exists(bootstrapperPath);
        if (reuseLocalForKeepVersion)
        {
            Emit(logWriter, StudioLogLevel.Info, "Bootstrapper",
                "KeepLayoutVersion enabled: reusing existing layout bootstrapper so the layout version stays pinned.");
        }
        else if (options.RefreshBootstrapper || !File.Exists(bootstrapperPath))
        {
            var statusProgress = new Progress<string>(msg => Emit(logWriter, StudioLogLevel.Info, "Bootstrapper", msg));
            var dl = await bootstrapperService.EnsureLatestBootstrapperAsync(
                httpClient,
                options.LayoutPath,
                options.Channel,
                options.Edition,
                forceRedownload: false,
                progress: statusProgress,
                cancellationToken: cancellationToken).ConfigureAwait(false);
            bootstrapperPath = dl.FilePath;
            Emit(logWriter, StudioLogLevel.Success, "Bootstrapper", dl.Message);
        }

        // Step 2: Automatic Config Rollback Snapshot + Pre-Update Catalog.json Backup for Bulletproof --clean
        if (options.CreateConfigSnapshot)
        {
            progress?.Report((18, "Creating rollback snapshot & pre-update catalog backup..."));
            var snap = await snapshotService.CreateSnapshotAsync(options.LayoutPath, cancellationToken: cancellationToken)
                .ConfigureAwait(false);
            if (snap is not null)
            {
                Emit(logWriter, StudioLogLevel.Info, "Snapshot",
                    $"Saved rollback snapshot '{snap.SnapshotId}' ({snap.CapturedFiles.Length} files).");
            }

            var backedUpCat = await snapshotService.BackupCatalogForCleanAsync(options.LayoutPath, cancellationToken)
                .ConfigureAwait(false);
            if (backedUpCat is not null)
            {
                Emit(logWriter, StudioLogLevel.Info, "Snapshot",
                    $"Preserved pre-update catalog '{Path.GetFileName(backedUpCat)}' for reliable post-update --clean.");
            }
        }

        var finalExitCode = 0;

        // Step 3: Create or Update Layout using validated .vsconfig
        if (options.RunLayoutUpdate)
        {
            progress?.Report((30, "Downloading / updating Visual Studio layout..."));

            string? generatedConfigPath = null;
            if (!options.ComponentIds.IsEmpty)
            {
                generatedConfigPath = Path.Combine(options.LayoutPath, ".vslayout-studio.generated.vsconfig");
                await VsConfigSerializer.WriteVsConfigAsync(generatedConfigPath, options.ComponentIds, cancellationToken)
                    .ConfigureAwait(false);
            }

            var updateArgs = BuildLayoutUpdateArguments(options, generatedConfigPath);
            finalExitCode = await processRunner.RunAsync(
                bootstrapperPath,
                updateArgs,
                options.LayoutPath,
                logWriter,
                tailVisualStudioTempLogs: true,
                cancellationToken: cancellationToken).ConfigureAwait(false);

            var updateDecoded = DiagnosticsService.DecodeExitCode(finalExitCode);
            Emit(logWriter, updateDecoded.IsSuccess ? StudioLogLevel.Success : StudioLogLevel.Error,
                "Update", $"Layout update exited with {finalExitCode}: {updateDecoded.Title}");

            if (!updateDecoded.IsSuccess)
            {
                var (bytesFail, _) = await LayoutInspector.ComputeDirectorySizeParallelAsync(options.LayoutPath, cancellationToken)
                    .ConfigureAwait(false);
                return new PipelineResult(false, finalExitCode, updateDecoded, bytesBefore, bytesFail, sw.Elapsed, updateDecoded.Description);
            }
        }

        // Step 4: Official --clean across BOTH Archive\<GUID>\Catalog.json AND saved old_catalogs\
        if (options.RunOfficialClean)
        {
            progress?.Report((68, "Cleaning obsolete packages via official --clean..."));
            var cleanResult = await RunOfficialCleanInternalAsync(
                bootstrapperPath,
                options.LayoutPath,
                options.PassiveMode,
                logWriter,
                cancellationToken).ConfigureAwait(false);

            if (!cleanResult.Succeeded)
            {
                Emit(logWriter, StudioLogLevel.Warning, "Clean",
                    $"Official --clean returned exit code {cleanResult.ExitCode}: {cleanResult.Summary}");
                finalExitCode = cleanResult.ExitCode;
            }
            else
            {
                Emit(logWriter, StudioLogLevel.Success, "Clean", cleanResult.Summary);
            }
        }

        // Step 5: Verify (and optionally Fix) payload integrity
        if (options.RunVerify)
        {
            progress?.Report((82, "Verifying layout payload integrity (--verify)..."));
            var verifyArgs = BuildMaintenanceArguments(options.LayoutPath, "--verify", options.PassiveMode);
            var verifyCode = await processRunner.RunAsync(
                bootstrapperPath,
                verifyArgs,
                options.LayoutPath,
                logWriter,
                tailVisualStudioTempLogs: true,
                cancellationToken: cancellationToken).ConfigureAwait(false);

            var verifyDecoded = DiagnosticsService.DecodeExitCode(verifyCode);
            if (!verifyDecoded.IsSuccess && options.RunFixOnVerifyFailure)
            {
                Emit(logWriter, StudioLogLevel.Warning, "Verify",
                    $"Verify reported issues (code {verifyCode}). Running automatic --fix...");
                progress?.Report((88, "Repairing missing or corrupt payloads (--fix)..."));

                var fixArgs = BuildMaintenanceArguments(options.LayoutPath, "--fix", options.PassiveMode);
                var fixCode = await processRunner.RunAsync(
                    bootstrapperPath,
                    fixArgs,
                    options.LayoutPath,
                    logWriter,
                    tailVisualStudioTempLogs: true,
                    cancellationToken: cancellationToken).ConfigureAwait(false);

                finalExitCode = fixCode;
                var fixDecoded = DiagnosticsService.DecodeExitCode(fixCode);
                Emit(logWriter, fixDecoded.IsSuccess ? StudioLogLevel.Success : StudioLogLevel.Error,
                    "Fix", $"--fix exited with {fixCode}: {fixDecoded.Title}");
            }
            else
            {
                Emit(logWriter, verifyDecoded.IsSuccess ? StudioLogLevel.Success : StudioLogLevel.Warning,
                    "Verify", $"--verify exited with {verifyCode}: {verifyDecoded.Title}");
                if (!verifyDecoded.IsSuccess)
                {
                    finalExitCode = verifyCode;
                }
            }
        }

        // Step 6: Sync response.json & Offline Client Deployment Kit
        if (options.SyncResponseJsonAndOfflineKit)
        {
            progress?.Report((94, "Generating Offline Client Deployment Kit..."));
            var kit = await offlineKitService.GenerateAsync(
                options.LayoutPath,
                options.Channel,
                options.Edition,
                options.Languages.IsEmpty ? ["en-US"] : options.Languages,
                options.IncludeRecommended,
                removeOos: true,
                cancellationToken: cancellationToken).ConfigureAwait(false);
            Emit(logWriter, StudioLogLevel.Success, "OfflineKit",
                $"Synced response.json and generated '{Path.GetFileName(kit.OfflineInstallScriptPath)}' + '{Path.GetFileName(kit.CertInstallScriptPath)}'.");
        }

        var (bytesAfter, _) = await LayoutInspector.ComputeDirectorySizeParallelAsync(options.LayoutPath, cancellationToken)
            .ConfigureAwait(false);

        progress?.Report((100, "Pipeline complete."));
        var finalDecoded = DiagnosticsService.DecodeExitCode(finalExitCode);

        return new PipelineResult(
            Succeeded: finalDecoded.IsSuccess,
            FinalExitCode: finalExitCode,
            ExitCodeDetails: finalDecoded,
            BytesBefore: bytesBefore,
            BytesAfter: bytesAfter,
            Elapsed: sw.Elapsed,
            Summary: finalDecoded.IsSuccess
                ? $"Completed in {sw.Elapsed:mm\\:ss}. Layout size: {LayoutInspector.FormatBytes(bytesBefore)} -> {LayoutInspector.FormatBytes(bytesAfter)}."
                : $"{finalDecoded.Title}: {finalDecoded.Description}");
    }

    public async Task<CleanupResult> RunOfficialCleanOnlyAsync(
        string layoutPath,
        VsChannelDefinition channel,
        VsEdition edition,
        bool passiveMode,
        ChannelWriter<LogEntry>? logWriter,
        CancellationToken cancellationToken = default)
    {
        await using var lease = await lockManager.AcquireAsync(layoutPath, TimeSpan.FromSeconds(30), cancellationToken)
            .ConfigureAwait(false);

        var bootstrapperPath = Path.Combine(layoutPath, channel.GetBootstrapperFileName(edition));
        if (!File.Exists(bootstrapperPath))
        {
            return new CleanupResult(false, 5003, 0, 0, 0, 0,
                $"Bootstrapper not found at '{bootstrapperPath}'. Refresh bootstrapper first.");
        }

        return await RunOfficialCleanInternalAsync(bootstrapperPath, layoutPath, passiveMode, logWriter, cancellationToken)
            .ConfigureAwait(false);
    }

    public static List<string> BuildLayoutUpdateArguments(PipelineOptions options, string? vsConfigPath)
    {
        var args = new List<string> { "--layout", options.LayoutPath };

        if (!string.IsNullOrWhiteSpace(vsConfigPath))
        {
            args.Add("--config");
            args.Add(vsConfigPath);
        }
        else if (!options.ComponentIds.IsEmpty)
        {
            foreach (var id in options.ComponentIds)
            {
                args.Add("--add");
                args.Add(id);
            }
        }

        if (options.IncludeRecommended) args.Add("--includeRecommended");
        if (options.IncludeOptional) args.Add("--includeOptional");

        if (!options.Languages.IsEmpty)
        {
            args.Add("--lang");
            foreach (var lang in options.Languages)
            {
                args.Add(lang);
            }
        }

        switch (options.Architecture)
        {
            case LayoutArchitecture.Arm64:
                args.Add("--arch");
                args.Add("arm64");
                break;
            case LayoutArchitecture.All:
                args.Add("--arch");
                args.Add("all");
                break;
        }

        if (options.KeepLayoutVersion) args.Add("--keepLayoutVersion");

        args.Add("--wait");
        if (options.PassiveMode) args.Add("--passive");

        return args;
    }

    public static List<string> BuildCleanArguments(
        string layoutPath,
        IEnumerable<string> archiveCatalogPaths,
        bool passiveMode)
    {
        var args = new List<string> { "--layout", layoutPath };
        foreach (var catalogPath in archiveCatalogPaths)
        {
            args.Add("--clean");
            args.Add(catalogPath);
        }
        args.Add("--wait");
        if (passiveMode) args.Add("--passive");
        return args;
    }

    public static List<string> BuildMaintenanceArguments(string layoutPath, string modeFlag, bool passiveMode)
    {
        var args = new List<string> { "--layout", layoutPath, modeFlag, "--wait" };
        if (passiveMode) args.Add("--passive");
        return args;
    }

    private async Task<CleanupResult> RunOfficialCleanInternalAsync(
        string bootstrapperPath,
        string layoutPath,
        bool passiveMode,
        ChannelWriter<LogEntry>? logWriter,
        CancellationToken cancellationToken)
    {
        var (bytesBefore, _) = await LayoutInspector.ComputeDirectorySizeParallelAsync(layoutPath, cancellationToken)
            .ConfigureAwait(false);
        var currentVersion = ConfigSnapshotService.ReadFastCatalogVersion(Path.Combine(layoutPath, "Catalog.json"));

        var archives = await LayoutInspector.ScanArchivesParallelAsync(layoutPath, cancellationToken)
            .ConfigureAwait(false);
        var savedOldCatalogs = snapshotService.ListSavedOldCatalogs(layoutPath);

        var catalogsToClean = new List<(string CatalogPath, bool IsArchiveFolder)>();
        foreach (var arch in archives)
        {
            var effectiveVersion = string.IsNullOrWhiteSpace(arch.Version) ||
                                   string.Equals(arch.Version, "Unknown", StringComparison.OrdinalIgnoreCase)
                ? ConfigSnapshotService.ReadFastCatalogVersion(arch.CatalogJsonPath)
                : arch.Version;

            if (!string.IsNullOrWhiteSpace(currentVersion) &&
                string.Equals(effectiveVersion, currentVersion, StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }
            catalogsToClean.Add((arch.CatalogJsonPath, true));
        }

        foreach (var (savedPath, savedVer) in savedOldCatalogs)
        {
            if (!string.IsNullOrWhiteSpace(currentVersion) &&
                string.Equals(savedVer, currentVersion, StringComparison.OrdinalIgnoreCase))
            {
                try { File.Delete(savedPath); } catch { }
                continue;
            }
            catalogsToClean.Add((savedPath, false));
        }

        if (catalogsToClean.Count == 0)
        {
            return new CleanupResult(true, 0, 0, 0, bytesBefore, bytesBefore,
                "No obsolete Archive or pre-update Catalog.json manifests waiting to be cleaned.");
        }

        Emit(logWriter, StudioLogLevel.Info, "Clean",
            $"Found {catalogsToClean.Count} obsolete catalog manifest(s). Running official --clean...");

        var cleanArgs = BuildCleanArguments(layoutPath, catalogsToClean.Select(c => c.CatalogPath), passiveMode);
        var exitCode = await processRunner.RunAsync(
            bootstrapperPath,
            cleanArgs,
            layoutPath,
            logWriter,
            tailVisualStudioTempLogs: true,
            cancellationToken: cancellationToken).ConfigureAwait(false);

        var decoded = DiagnosticsService.DecodeExitCode(exitCode);
        if (decoded.IsSuccess)
        {
            foreach (var (catPath, isArchiveFolder) in catalogsToClean)
            {
                try
                {
                    if (isArchiveFolder)
                    {
                        var guidDir = Path.GetDirectoryName(catPath);
                        if (!string.IsNullOrWhiteSpace(guidDir) && Directory.Exists(guidDir))
                        {
                            Directory.Delete(guidDir, recursive: true);
                        }
                    }
                    else if (File.Exists(catPath))
                    {
                        File.Delete(catPath);
                    }
                }
                catch { /* best-effort */ }
            }
        }
        else
        {
            Emit(logWriter, StudioLogLevel.Warning, "Clean",
                "Retaining saved catalog manifests so --clean can be retried safely.");
        }

        var (bytesAfter, _) = await LayoutInspector.ComputeDirectorySizeParallelAsync(layoutPath, cancellationToken)
            .ConfigureAwait(false);

        var reclaimed = Math.Max(0, bytesBefore - bytesAfter);
        return new CleanupResult(
            Succeeded: decoded.IsSuccess,
            ExitCode: exitCode,
            ArchivesCleaned: decoded.IsSuccess ? catalogsToClean.Count : 0,
            OrphansDeleted: 0,
            BytesBefore: bytesBefore,
            BytesAfter: bytesAfter,
            Summary: decoded.IsSuccess
                ? $"Cleaned {catalogsToClean.Count} obsolete catalog(s). Reclaimed {LayoutInspector.FormatBytes(reclaimed)}."
                : $"--clean failed with code {exitCode}: {decoded.Title}");
    }

    private static void Emit(ChannelWriter<LogEntry>? writer, StudioLogLevel level, string source, string message)
    {
        writer?.TryWrite(new LogEntry(DateTimeOffset.UtcNow, level, source, message));
    }
}

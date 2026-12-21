using System.Collections.Immutable;

namespace VSLayoutStudio.Core.Models;

public sealed record ArchiveSnapshot(
    string GuidFolderName,
    string CatalogJsonPath,
    string Version,
    DateTimeOffset LastModifiedUtc,
    long FolderSizeBytes);

public sealed record LayoutState(
    string LayoutPath,
    bool Exists,
    bool IsPathLengthValid,
    int PathLength,
    string? DetectedChannelId,
    VsEdition? DetectedEdition,
    string? LocalProductVersion,
    string? LocalBuildVersion,
    string? BootstrapperPath,
    string? BootstrapperVersion,
    bool BootstrapperSignatureValid,
    long TotalSizeBytes,
    long FreeDiskSpaceBytes,
    int TotalPackageFolders,
    ImmutableArray<ArchiveSnapshot> Archives,
    ImmutableArray<string> ConfiguredComponentIds,
    ImmutableArray<string> ConfiguredLanguages,
    bool HasLayoutJson,
    bool HasResponseJson,
    bool HasLayoutVsConfig,
    bool HasCertificatesFolder);

public enum MigrationStatus
{
    Valid,
    Redundant,
    VersionDrifted,
    OutOfSupport,
    Removed
}

public sealed record ComponentMigrationItem(
    string OriginalId,
    MigrationStatus Status,
    string? SuggestedReplacementId,
    string? DisplayName,
    string Reason);

public sealed record MigrationReport(
    DateTimeOffset GeneratedAtUtc,
    ImmutableArray<ComponentMigrationItem> Items)
{
    public int ValidCount => Items.Count(i => i.Status == MigrationStatus.Valid);
    public int RedundantCount => Items.Count(i => i.Status == MigrationStatus.Redundant);
    public int DriftedCount => Items.Count(i => i.Status == MigrationStatus.VersionDrifted);
    public int OutOfSupportCount => Items.Count(i => i.Status == MigrationStatus.OutOfSupport);
    public int RemovedCount => Items.Count(i => i.Status == MigrationStatus.Removed);
    public bool HasActionableIssues => DriftedCount > 0 || RemovedCount > 0 || OutOfSupportCount > 0;
}

public sealed record PreflightDiffReport(
    bool IsPathValid,
    bool IsElevated,
    bool HasRunningVsProcesses,
    ImmutableArray<string> RunningBlockingProcesses,
    string? LocalVersion,
    string OnlineVersion,
    int AddedPackageCount,
    int UpdatedPackageCount,
    int ObsoletedPackageCount,
    long EstimatedDownloadBytes,
    long EstimatedReclaimableBytes,
    long FreeDiskSpaceBytes,
    bool HasSufficientDiskSpace,
    ImmutableArray<string> Warnings);

public sealed record OrphanEntry(
    string FolderName,
    string FullPath,
    long SizeBytes,
    DateTimeOffset LastModifiedUtc,
    string Reason);

public sealed record OrphanAuditReport(
    DateTimeOffset ScannedAtUtc,
    int TotalDirectoriesScanned,
    ImmutableArray<OrphanEntry> Orphans)
{
    public long TotalReclaimableBytes => Orphans.Sum(o => o.SizeBytes);
}

public sealed record CleanupResult(
    bool Succeeded,
    int ExitCode,
    int ArchivesCleaned,
    int OrphansDeleted,
    long BytesBefore,
    long BytesAfter,
    string Summary)
{
    public long BytesReclaimed => Math.Max(0, BytesBefore - BytesAfter);
}

public sealed record ConfigSnapshotEntry(
    string SnapshotId,
    string DirectoryPath,
    DateTimeOffset CreatedAtUtc,
    ImmutableArray<string> CapturedFiles);

public enum StudioLogLevel
{
    Debug,
    Info,
    Success,
    Warning,
    Error,
    Bootstrapper
}

public sealed record LogEntry(
    DateTimeOffset TimestampUtc,
    StudioLogLevel Level,
    string Source,
    string Message,
    bool IsVerbose = false,
    string? RawMessage = null)
{
    public DateTimeOffset TimestampLocal => TimestampUtc.ToLocalTime();

    public string LevelTag => Level switch
    {
        StudioLogLevel.Success => "OK",
        StudioLogLevel.Warning => "WARN",
        StudioLogLevel.Error => "ERROR",
        StudioLogLevel.Debug => "DEBUG",
        StudioLogLevel.Bootstrapper => "VS",
        _ => "INFO"
    };
}

public sealed record ExitCodeInfo(
    int Code,
    string Title,
    string Description,
    string Remediation,
    bool IsSuccess);

public sealed record LogDiagnosticFinding(
    string LogFileName,
    string Severity,
    string Summary,
    string RawSnippet);

public sealed record SupportBundleResult(
    string ZipPath,
    int IncludedFileCount,
    long ZipSizeBytes);

public sealed record ProxySettings(
    bool UseSystemProxy = true,
    string? CustomProxyUrl = null,
    string? Username = null,
    string? Password = null,
    int MaxRetries = 4,
    int BaseRetryDelaySeconds = 2);

public sealed record AppSettings(
    string DefaultLayoutPath,
    string PreferredChannelKey,
    VsEdition PreferredEdition,
    string ThemeMode,
    bool IncludeRecommended,
    bool IncludeOptional,
    LayoutArchitecture Architecture,
    ImmutableArray<string> SelectedLanguages,
    ImmutableArray<string> SelectedComponentIds,
    bool AutoCleanAfterUpdate,
    bool AutoVerifyAfterUpdate,
    bool AutoFixOnVerifyFailure,
    bool KeepLayoutVersion,
    ProxySettings Proxy)
{
    public static AppSettings CreateDefault() => new(
        DefaultLayoutPath: @"D:\Download\Visual",
        PreferredChannelKey: "auto",
        PreferredEdition: VsEdition.Enterprise,
        ThemeMode: "Dark",
        IncludeRecommended: true,
        IncludeOptional: true,
        Architecture: LayoutArchitecture.X64,
        SelectedLanguages: ["en-US"],
        SelectedComponentIds: [],
        AutoCleanAfterUpdate: true,
        AutoVerifyAfterUpdate: true,
        AutoFixOnVerifyFailure: false,
        KeepLayoutVersion: false,
        Proxy: new ProxySettings());
}

public sealed record PipelineOptions(
    string LayoutPath,
    VsChannelDefinition Channel,
    VsEdition Edition,
    ImmutableArray<string> ComponentIds,
    ImmutableArray<string> Languages,
    bool IncludeRecommended,
    bool IncludeOptional,
    LayoutArchitecture Architecture,
    bool RefreshBootstrapper,
    bool CreateConfigSnapshot,
    bool RunLayoutUpdate,
    bool KeepLayoutVersion,
    bool RunOfficialClean,
    bool RunVerify,
    bool RunFixOnVerifyFailure,
    bool SyncResponseJsonAndOfflineKit,
    bool PassiveMode);

public sealed record PipelineResult(
    bool Succeeded,
    int FinalExitCode,
    ExitCodeInfo ExitCodeDetails,
    long BytesBefore,
    long BytesAfter,
    TimeSpan Elapsed,
    string Summary);

public sealed record CliOptions(
    bool IsCliMode,
    bool ShowHelp,
    bool AutoUpdate,
    bool Clean,
    bool Verify,
    bool Fix,
    bool GenerateOfflineKit,
    bool Silent,
    string? LayoutPath,
    string? ChannelKey,
    VsEdition Edition,
    string? ImportBatPath,
    string? ConfigPath);

public sealed record ParsedBatchScript(
    string? LayoutPath,
    VsEdition DetectedEdition,
    ImmutableArray<string> ComponentIds,
    ImmutableArray<string> Languages,
    bool IncludeRecommended,
    bool IncludeOptional,
    LayoutArchitecture Architecture,
    string? ConfigFilePath,
    bool UseLatestInstaller);

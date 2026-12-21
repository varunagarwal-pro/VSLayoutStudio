using System.Collections.Immutable;
using System.Collections.ObjectModel;
using System.IO;
using System.Net.Http;
using System.Threading.Channels;
using System.Windows;
using System.Windows.Input;
using VSLayoutStudio.Core.Concurrency;
using VSLayoutStudio.Core.Models;
using VSLayoutStudio.Core.Network;
using VSLayoutStudio.Core.Operations;
using VSLayoutStudio.Core.Parsing;

namespace VSLayoutStudio.UI.ViewModels;

public sealed class MainViewModel : ObservableObject, IDisposable
{
    private readonly string _settingsPath;
    private readonly LayoutLockManager _lockManager = new();
    private readonly LatestWinsCoordinator _refreshCoordinator = new();
    private readonly LayoutInspector _inspector = new();
    private readonly ManifestService _manifestService = new();
    private readonly BootstrapperService _bootstrapperService = new();
    private readonly ConfigSnapshotService _snapshotService = new();
    private readonly ProcessRunner _processRunner = new();
    private readonly OrphanAuditorService _orphanAuditor = new();
    private readonly OfflineDeploymentKitService _offlineKitService = new();
    private readonly LayoutPipelineService _pipelineService;

    private readonly Channel<LogEntry> _logChannel;
    private readonly CancellationTokenSource _logPumpCts = new();
    private readonly List<LogEntry> _allLogs = [];
    private readonly Lock _logBufferLock = new();

    private HttpClient _httpClient;
    private CancellationTokenSource? _activeOperationCts;
    private CancellationTokenSource? _localScanDebounceCts;
    private CatalogSnapshot? _liveCatalog;
    private LayoutState? _localState;
    private MigrationReport? _lastMigrationReport;
    private HashSet<string> _importedComponentIds = new(StringComparer.OrdinalIgnoreCase);

    // Navigation
    private int _selectedNavIndex;

    // Core Configuration
    private string _layoutPath = @"D:\Download\Visual";
    private VsChannelDefinition _selectedChannel;
    private VsEdition _selectedEdition = VsEdition.Enterprise;
    private LayoutArchitecture _selectedArchitecture = LayoutArchitecture.X64;
    private bool _includeRecommended = true;
    private bool _includeOptional = true;
    private bool _autoCleanAfterUpdate = true;
    private bool _autoVerifyAfterUpdate = true;
    private bool _autoFixOnVerifyFailure;
    private bool _keepLayoutVersion;
    private bool _refreshBootstrapper = true;
    private bool _syncOfflineKit = true;
    private bool _passiveMode = true;
    private string _themeMode = "Dark";

    // Log Filtering
    private bool _showVerboseLogs;
    private bool _errorsOnlyLogs;
    private string _logSearchText = string.Empty;

    // Proxy Settings
    private bool _useSystemProxy = true;
    private string _customProxyUrl = string.Empty;
    private string _proxyUsername = string.Empty;
    private string _proxyPassword = string.Empty;
    private int _maxRetries = 4;

    // Status & Metrics
    private bool _isBusy;
    private int _progressPercent;
    private string _statusMessage = "Ready — click Refresh to inspect layout and fetch live Microsoft catalog.";
    private string _localVersionDisplay = "Not scanned";
    private string _onlineVersionDisplay = "Not fetched";
    private string _layoutSizeDisplay = "0 B";
    private string _freeDiskDisplay = "—";
    private string _reclaimableDisplay = "0 B";
    private string _bootstrapperStatusDisplay = "Not checked";
    private string _pathHealthText = "Path OK (< 80 chars)";
    private bool _isPathHealthy = true;
    private bool _isElevated;
    private int _pendingArchiveCount;
    private int _driftIssueCount;
    private string _preflightSummary = "Run Refresh to preview package additions, updates, and disk impact.";
    private string _lastExitCodeBanner = "No operations executed yet.";
    private string _catalogSearchText = string.Empty;
    private string _catalogTypeFilter = "All";

    public MainViewModel()
    {
        _settingsPath = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "VSLayoutStudio",
            "settings.json");

        var settings = VsConfigSerializer.LoadSettings(_settingsPath);
        var proxy = settings.Proxy ?? new ProxySettings();
        var savedLangs = settings.SelectedLanguages.IsDefaultOrEmpty
            ? ImmutableArray.Create("en-US")
            : settings.SelectedLanguages;

        _layoutPath = string.IsNullOrWhiteSpace(settings.DefaultLayoutPath) ? @"D:\Download\Visual" : settings.DefaultLayoutPath;
        _selectedEdition = settings.PreferredEdition;
        _selectedArchitecture = settings.Architecture;
        _includeRecommended = settings.IncludeRecommended;
        _includeOptional = settings.IncludeOptional;
        _autoCleanAfterUpdate = settings.AutoCleanAfterUpdate;
        _autoVerifyAfterUpdate = settings.AutoVerifyAfterUpdate;
        _autoFixOnVerifyFailure = settings.AutoFixOnVerifyFailure;
        _keepLayoutVersion = settings.KeepLayoutVersion;
        _themeMode = string.IsNullOrWhiteSpace(settings.ThemeMode) ? "Dark" : settings.ThemeMode;
        _useSystemProxy = proxy.UseSystemProxy;
        _customProxyUrl = proxy.CustomProxyUrl ?? string.Empty;
        _proxyUsername = proxy.Username ?? string.Empty;
        _proxyPassword = proxy.Password ?? string.Empty;
        _maxRetries = proxy.MaxRetries;

        _selectedChannel = OfficialVsChannels.FindByChannelIdOrDefault(settings.PreferredChannelKey);
        _isElevated = LayoutInspector.IsProcessElevated();
        _httpClient = ResilientHttpClientFactory.Create(proxy);

        _pipelineService = new LayoutPipelineService(
            _lockManager,
            _bootstrapperService,
            _snapshotService,
            _processRunner,
            _offlineKitService);

        foreach (var (code, name) in OfficialVsChannels.SupportedLanguages)
        {
            var isSel = savedLangs.Contains(code, StringComparer.OrdinalIgnoreCase);
            var langItem = new SelectableLanguageItem(code, name, isSel);
            langItem.PropertyChanged += (_, _) => OnPropertyChanged(nameof(CommandPreviewText));
            Languages.Add(langItem);
        }

        _logChannel = Channel.CreateBounded<LogEntry>(new BoundedChannelOptions(4096)
        {
            SingleReader = true,
            FullMode = BoundedChannelFullMode.DropOldest
        });

        _ = PumpLogsToUiAsync(_logPumpCts.Token);

        RefreshAllCommand = new AsyncRelayCommand(RefreshAllAsync, () => !IsBusy);
        RunFullPipelineCommand = new AsyncRelayCommand(RunFullPipelineAsync, () => !IsBusy && IsPathHealthy);
        RunCleanOnlyCommand = new AsyncRelayCommand(RunOfficialCleanOnlyAsync, () => !IsBusy);
        RunOrphanAuditCommand = new AsyncRelayCommand(RunOrphanAuditAsync, () => !IsBusy);
        DeleteSelectedOrphansCommand = new AsyncRelayCommand(DeleteSelectedOrphansAsync, () => !IsBusy && Orphans.Count > 0);
        RunVerifyCommand = new AsyncRelayCommand(() => RunMaintenanceAsync(fix: false), () => !IsBusy);
        RunFixCommand = new AsyncRelayCommand(() => RunMaintenanceAsync(fix: true), () => !IsBusy);
        AutoMigrateDriftedCommand = new RelayCommand(ApplyAutoMigration, () => _lastMigrationReport is not null);
        GenerateOfflineKitCommand = new AsyncRelayCommand(GenerateOfflineKitAsync, () => !IsBusy);
        ScanTempLogsCommand = new AsyncRelayCommand(ScanTempLogsAsync, () => !IsBusy);
        SaveProxyAndSettingsCommand = new AsyncRelayCommand(SaveSettingsAsync);
        ToggleThemeCommand = new RelayCommand(ToggleTheme);
        CancelOperationCommand = new RelayCommand(CancelActiveOperation, () => IsBusy);
        ClearLogsCommand = new RelayCommand(ClearLogs);
        CopyLogsCommand = new RelayCommand(CopyLogsToClipboard);

        ValidatePathHealth();
    }

    public string AppVersionDisplay => "v0.14.3+20261221";
    public ImmutableArray<VsChannelDefinition> AvailableChannels => OfficialVsChannels.All;
    public Array AvailableEditions => Enum.GetValues<VsEdition>();
    public Array AvailableArchitectures => Enum.GetValues<LayoutArchitecture>();
    public string[] CatalogFilterOptions { get; } = ["All", "Workloads", "Groups", "Components", "Selected"];

    public ObservableCollection<SelectableCatalogItem> FilteredCatalogItems { get; } = [];
    public ObservableCollection<ComponentMigrationItem> MigrationItems { get; } = [];
    public ObservableCollection<ArchiveSnapshot> Archives { get; } = [];
    public ObservableCollection<SelectableOrphanItem> Orphans { get; } = [];
    public ObservableCollection<ConfigSnapshotEntry> Snapshots { get; } = [];
    public ObservableCollection<SelectableLanguageItem> Languages { get; } = [];
    public ObservableCollection<LogEntry> ConsoleLogs { get; } = [];
    public ObservableCollection<LogDiagnosticFinding> DiagnosticFindings { get; } = [];
    public ObservableCollection<string> PreflightWarnings { get; } = [];

    private readonly List<SelectableCatalogItem> _masterCatalogItems = [];

    // Commands
    public ICommand RefreshAllCommand { get; }
    public ICommand RunFullPipelineCommand { get; }
    public ICommand RunCleanOnlyCommand { get; }
    public ICommand RunOrphanAuditCommand { get; }
    public ICommand DeleteSelectedOrphansCommand { get; }
    public ICommand RunVerifyCommand { get; }
    public ICommand RunFixCommand { get; }
    public ICommand AutoMigrateDriftedCommand { get; }
    public ICommand GenerateOfflineKitCommand { get; }
    public ICommand ScanTempLogsCommand { get; }
    public ICommand SaveProxyAndSettingsCommand { get; }
    public ICommand ToggleThemeCommand { get; }
    public ICommand CancelOperationCommand { get; }
    public ICommand ClearLogsCommand { get; }
    public ICommand CopyLogsCommand { get; }

    public int SelectedNavIndex
    {
        get => _selectedNavIndex;
        set => SetProperty(ref _selectedNavIndex, value);
    }

    public string LayoutPath
    {
        get => _layoutPath;
        set
        {
            if (SetProperty(ref _layoutPath, value))
            {
                ValidatePathHealth();
                OnPropertyChanged(nameof(CommandPreviewText));
                ScheduleLocalLayoutScan();
            }
        }
    }

    public VsChannelDefinition SelectedChannel
    {
        get => _selectedChannel;
        set
        {
            if (SetProperty(ref _selectedChannel, value))
            {
                OnlineVersionDisplay = "Not fetched";
                PreflightSummary = "Channel changed — click Refresh Online to compare against this channel.";
                OnPropertyChanged(nameof(CommandPreviewText));
            }
        }
    }

    public VsEdition SelectedEdition
    {
        get => _selectedEdition;
        set
        {
            if (SetProperty(ref _selectedEdition, value))
            {
                OnPropertyChanged(nameof(CommandPreviewText));
            }
        }
    }

    public LayoutArchitecture SelectedArchitecture
    {
        get => _selectedArchitecture;
        set
        {
            if (SetProperty(ref _selectedArchitecture, value))
            {
                OnPropertyChanged(nameof(CommandPreviewText));
            }
        }
    }

    public bool IncludeRecommended
    {
        get => _includeRecommended;
        set
        {
            if (SetProperty(ref _includeRecommended, value))
            {
                OnPropertyChanged(nameof(CommandPreviewText));
            }
        }
    }

    public bool IncludeOptional
    {
        get => _includeOptional;
        set
        {
            if (SetProperty(ref _includeOptional, value))
            {
                OnPropertyChanged(nameof(CommandPreviewText));
            }
        }
    }

    public bool AutoCleanAfterUpdate
    {
        get => _autoCleanAfterUpdate;
        set => SetProperty(ref _autoCleanAfterUpdate, value);
    }

    public bool AutoVerifyAfterUpdate
    {
        get => _autoVerifyAfterUpdate;
        set => SetProperty(ref _autoVerifyAfterUpdate, value);
    }

    public bool AutoFixOnVerifyFailure
    {
        get => _autoFixOnVerifyFailure;
        set => SetProperty(ref _autoFixOnVerifyFailure, value);
    }

    public bool KeepLayoutVersion
    {
        get => _keepLayoutVersion;
        set
        {
            if (SetProperty(ref _keepLayoutVersion, value))
            {
                OnPropertyChanged(nameof(CommandPreviewText));
            }
        }
    }

    public bool RefreshBootstrapper
    {
        get => _refreshBootstrapper;
        set => SetProperty(ref _refreshBootstrapper, value);
    }

    public bool SyncOfflineKit
    {
        get => _syncOfflineKit;
        set => SetProperty(ref _syncOfflineKit, value);
    }

    public bool ShowVerboseLogs
    {
        get => _showVerboseLogs;
        set
        {
            if (SetProperty(ref _showVerboseLogs, value))
            {
                ApplyLogFilter();
            }
        }
    }

    public bool ErrorsOnlyLogs
    {
        get => _errorsOnlyLogs;
        set
        {
            if (SetProperty(ref _errorsOnlyLogs, value))
            {
                ApplyLogFilter();
            }
        }
    }

    public string LogSearchText
    {
        get => _logSearchText;
        set
        {
            if (SetProperty(ref _logSearchText, value))
            {
                ApplyLogFilter();
            }
        }
    }

    public string CommandPreviewText
    {
        get
        {
            var exe = SelectedChannel.GetBootstrapperFileName(SelectedEdition);
            var ids = GetSelectedComponentIds();
            var langs = Languages.Where(l => l.IsSelected).Select(l => l.Code).ToArray();
            if (langs.Length == 0) langs = ["en-US"];

            var opts = new PipelineOptions(
                LayoutPath: LayoutPath,
                Channel: SelectedChannel,
                Edition: SelectedEdition,
                ComponentIds: [.. ids],
                Languages: [.. langs],
                IncludeRecommended: IncludeRecommended,
                IncludeOptional: IncludeOptional,
                Architecture: SelectedArchitecture,
                RefreshBootstrapper: RefreshBootstrapper,
                CreateConfigSnapshot: true,
                RunLayoutUpdate: true,
                KeepLayoutVersion: KeepLayoutVersion,
                RunOfficialClean: AutoCleanAfterUpdate,
                RunVerify: AutoVerifyAfterUpdate,
                RunFixOnVerifyFailure: AutoFixOnVerifyFailure,
                SyncResponseJsonAndOfflineKit: SyncOfflineKit,
                PassiveMode: PassiveMode);

            var args = LayoutPipelineService.BuildLayoutUpdateArguments(
                opts,
                ids.Count > 0 ? Path.Combine(LayoutPath, ".vslayout-studio.generated.vsconfig") : null);
            return $"{exe} {string.Join(' ', args.Select(a => a.Contains(' ') ? $"\"{a}\"" : a))}";
        }
    }

    public bool PassiveMode
    {
        get => _passiveMode;
        set => SetProperty(ref _passiveMode, value);
    }

    public string ThemeMode
    {
        get => _themeMode;
        set
        {
            if (SetProperty(ref _themeMode, value))
            {
                OnPropertyChanged(nameof(ThemeButtonLabel));
            }
        }
    }

    public string ThemeButtonLabel =>
        string.Equals(ThemeMode, "Light", StringComparison.OrdinalIgnoreCase) ? "Dark Mode" : "Light Mode";

    public bool UseSystemProxy { get => _useSystemProxy; set => SetProperty(ref _useSystemProxy, value); }
    public string CustomProxyUrl { get => _customProxyUrl; set => SetProperty(ref _customProxyUrl, value); }
    public string ProxyUsername { get => _proxyUsername; set => SetProperty(ref _proxyUsername, value); }
    public string ProxyPassword { get => _proxyPassword; set => SetProperty(ref _proxyPassword, value); }
    public int MaxRetries { get => _maxRetries; set => SetProperty(ref _maxRetries, value); }

    public bool IsBusy
    {
        get => _isBusy;
        private set
        {
            if (SetProperty(ref _isBusy, value))
            {
                RelayCommand.RaiseCanExecuteChanged();
            }
        }
    }

    public int ProgressPercent { get => _progressPercent; private set => SetProperty(ref _progressPercent, value); }
    public string StatusMessage { get => _statusMessage; private set => SetProperty(ref _statusMessage, value); }
    public string LocalVersionDisplay { get => _localVersionDisplay; private set => SetProperty(ref _localVersionDisplay, value); }
    public string OnlineVersionDisplay { get => _onlineVersionDisplay; private set => SetProperty(ref _onlineVersionDisplay, value); }
    public string LayoutSizeDisplay { get => _layoutSizeDisplay; private set => SetProperty(ref _layoutSizeDisplay, value); }
    public string FreeDiskDisplay { get => _freeDiskDisplay; private set => SetProperty(ref _freeDiskDisplay, value); }
    public string ReclaimableDisplay { get => _reclaimableDisplay; private set => SetProperty(ref _reclaimableDisplay, value); }
    public string BootstrapperStatusDisplay { get => _bootstrapperStatusDisplay; private set => SetProperty(ref _bootstrapperStatusDisplay, value); }
    public string PathHealthText { get => _pathHealthText; private set => SetProperty(ref _pathHealthText, value); }
    public bool IsPathHealthy { get => _isPathHealthy; private set => SetProperty(ref _isPathHealthy, value); }
    public bool IsElevated => _isElevated;
    public string ElevationBadgeText => _isElevated ? "Administrator" : "Standard User";
    public int PendingArchiveCount { get => _pendingArchiveCount; private set => SetProperty(ref _pendingArchiveCount, value); }
    public int DriftIssueCount { get => _driftIssueCount; private set => SetProperty(ref _driftIssueCount, value); }
    public string PreflightSummary { get => _preflightSummary; private set => SetProperty(ref _preflightSummary, value); }
    public string LastExitCodeBanner { get => _lastExitCodeBanner; private set => SetProperty(ref _lastExitCodeBanner, value); }

    public string CatalogSearchText
    {
        get => _catalogSearchText;
        set
        {
            if (SetProperty(ref _catalogSearchText, value))
            {
                ApplyCatalogFilter();
            }
        }
    }

    public string CatalogTypeFilter
    {
        get => _catalogTypeFilter;
        set
        {
            if (SetProperty(ref _catalogTypeFilter, value))
            {
                ApplyCatalogFilter();
            }
        }
    }

    public void ScheduleLocalLayoutScan()
    {
        _localScanDebounceCts?.Cancel();
        _localScanDebounceCts?.Dispose();
        _localScanDebounceCts = new CancellationTokenSource();
        var ct = _localScanDebounceCts.Token;

        _ = Task.Run(async () =>
        {
            try
            {
                await Task.Delay(250, ct).ConfigureAwait(false);
                if (!ct.IsCancellationRequested)
                {
                    await InspectLocalLayoutAsync(ct).ConfigureAwait(false);
                }
            }
            catch (OperationCanceledException)
            {
                // Superseded by newer path edit.
            }
        }, ct);
    }

    public async Task InspectLocalLayoutAsync(CancellationToken externalCt = default)
    {
        var pathSnapshot = LayoutPath?.Trim() ?? string.Empty;
        if (string.IsNullOrWhiteSpace(pathSnapshot))
        {
            return;
        }

        var (seq, coordCt) = _refreshCoordinator.BeginNext();
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(coordCt, externalCt);
        var ct = linked.Token;

        try
        {
            var localState = await _inspector.InspectAsync(pathSnapshot, ct).ConfigureAwait(false);
            if (!_refreshCoordinator.IsLatest(seq))
            {
                return;
            }

            var snapshots = _snapshotService.ListSnapshots(pathSnapshot);
            var dispatcher = Application.Current?.Dispatcher;
            if (dispatcher is null || dispatcher.HasShutdownStarted)
            {
                return;
            }

            await dispatcher.InvokeAsync(() =>
            {
                if (!_refreshCoordinator.IsLatest(seq)) return;
                ApplyLocalStateToUi(localState, snapshots);
                StatusMessage = localState.Exists
                    ? $"Scanned '{pathSnapshot}' ({LayoutInspector.FormatBytes(localState.TotalSizeBytes)})."
                    : $"Folder '{pathSnapshot}' does not exist yet — ready to create a new layout.";
            });
        }
        catch (OperationCanceledException)
        {
            // Superseded by newer scan.
        }
        catch (Exception ex)
        {
            Log(StudioLogLevel.Warning, "Scan", $"Local scan skipped: {ex.Message}");
        }
    }

    private void ApplyLocalStateToUi(LayoutState localState, ImmutableArray<ConfigSnapshotEntry> snapshots)
    {
        _localState = localState;

        if (localState.DetectedEdition is VsEdition detectedEd)
        {
            SelectedEdition = detectedEd;
        }

        if (!string.IsNullOrWhiteSpace(localState.DetectedChannelId))
        {
            var matchedChannel = OfficialVsChannels.All.FirstOrDefault(c =>
                string.Equals(c.ChannelId, localState.DetectedChannelId, StringComparison.OrdinalIgnoreCase));
            if (matchedChannel is not null)
            {
                SelectedChannel = matchedChannel;
            }
        }

        LocalVersionDisplay = localState.Exists
            ? (localState.LocalProductVersion ?? "Detected (no manifest)")
            : "New Layout";
        LayoutSizeDisplay = LayoutInspector.FormatBytes(localState.TotalSizeBytes);
        FreeDiskDisplay = localState.FreeDiskSpaceBytes >= 0
            ? LayoutInspector.FormatBytes(localState.FreeDiskSpaceBytes)
            : "Unavailable";
        BootstrapperStatusDisplay = localState.BootstrapperPath is not null
            ? $"v{localState.BootstrapperVersion ?? "?"} ({(localState.BootstrapperSignatureValid ? "Signed ✓" : "Unverified")})"
            : "Will auto-download";

        Archives.Clear();
        foreach (var arch in localState.Archives) Archives.Add(arch);
        PendingArchiveCount = localState.Archives.Length;

        Snapshots.Clear();
        foreach (var snap in snapshots) Snapshots.Add(snap);

        if (_importedComponentIds.Count == 0 && !localState.ConfiguredComponentIds.IsEmpty)
        {
            foreach (var id in localState.ConfiguredComponentIds) _importedComponentIds.Add(id);
        }

        if (localState.Exists && !localState.ConfiguredLanguages.IsEmpty)
        {
            foreach (var langItem in Languages)
            {
                langItem.IsSelected = localState.ConfiguredLanguages.Contains(langItem.Code, StringComparer.OrdinalIgnoreCase);
            }
        }

        OnPropertyChanged(nameof(CommandPreviewText));
    }

    public async Task RefreshAllAsync()
    {
        var (seq, ct) = _refreshCoordinator.BeginNext();
        IsBusy = true;
        ProgressPercent = 15;
        OnlineVersionDisplay = "Fetching...";
        PreflightSummary = $"Querying '{SelectedChannel.DisplayName}'...";
        StatusMessage = "Inspecting local layout and fetching live Microsoft catalog in parallel...";
        Log(StudioLogLevel.Info, "Refresh", $"Scanning '{LayoutPath}' and querying '{SelectedChannel.DisplayName}'...");

        try
        {
            var localTask = _inspector.InspectAsync(LayoutPath, ct);
            var catalogTask = _manifestService.FetchLiveCatalogAsync(
                _httpClient,
                SelectedChannel,
                new Progress<string>(msg => StatusMessage = msg),
                ct);

            await Task.WhenAll(localTask, catalogTask);

            if (!_refreshCoordinator.IsLatest(seq))
            {
                return; // Superseded by a newer refresh call — zero stale state race.
            }

            _localState = await localTask;
            _liveCatalog = await catalogTask;

            ApplyLocalStateToUi(_localState, _snapshotService.ListSnapshots(LayoutPath));
            OnlineVersionDisplay = _liveCatalog.ChannelInfo.ProductDisplayVersion;

            // Populate searchable catalog preserving current, imported, or detected selections
            var currentSelections = GetSelectedComponentIds().ToHashSet(StringComparer.OrdinalIgnoreCase);
            if (currentSelections.Count == 0 && _importedComponentIds.Count > 0)
            {
                foreach (var id in _importedComponentIds) currentSelections.Add(id);
            }

            var preflight = await _inspector.BuildPreflightDiffAsync(
                _localState,
                _liveCatalog,
                ct,
                currentSelections.Count > 0 ? currentSelections : null);
            if (!_refreshCoordinator.IsLatest(seq)) return;

            ReclaimableDisplay = LayoutInspector.FormatBytes(preflight.EstimatedReclaimableBytes);
            PreflightSummary =
                $"Pre-Flight Diff: +{preflight.AddedPackageCount} new · ↻{preflight.UpdatedPackageCount} updated · " +
                $"−{preflight.ObsoletedPackageCount} obsolete · Est. Download: {LayoutInspector.FormatBytes(preflight.EstimatedDownloadBytes)}";

            PreflightWarnings.Clear();
            foreach (var w in preflight.Warnings) PreflightWarnings.Add(w);

            RebuildMasterCatalog(_liveCatalog, currentSelections);

            if (currentSelections.Count > 0)
            {
                RunMigrationAnalysis(currentSelections);
            }

            ProgressPercent = 100;
            StatusMessage = $"Synced with Microsoft {_liveCatalog.ChannelInfo.ProductDisplayVersion} ({_liveCatalog.SelectableById.Count:N0} selectable items).";
            Log(StudioLogLevel.Success, "Refresh", StatusMessage);
        }
        catch (OperationCanceledException)
        {
            Log(StudioLogLevel.Info, "Refresh", "Previous refresh canceled.");
        }
        catch (Exception ex)
        {
            OnlineVersionDisplay = "Error";
            PreflightSummary = $"Refresh failed: {ex.Message}";
            StatusMessage = $"Refresh failed: {ex.Message}";
            Log(StudioLogLevel.Error, "Refresh", ex.Message);
        }
        finally
        {
            if (_refreshCoordinator.IsLatest(seq))
            {
                IsBusy = false;
            }
        }
    }

    public async Task ImportLegacyScriptAsync(string batFilePath)
    {
        try
        {
            var parsed = BatchScriptParser.ParseFile(batFilePath);
            if (!string.IsNullOrWhiteSpace(parsed.LayoutPath))
            {
                LayoutPath = parsed.LayoutPath;
            }

            SelectedEdition = parsed.DetectedEdition;
            IncludeRecommended = parsed.IncludeRecommended;
            IncludeOptional = parsed.IncludeOptional;
            SelectedArchitecture = parsed.Architecture;

            foreach (var langItem in Languages)
            {
                langItem.IsSelected = parsed.Languages.Contains(langItem.Code, StringComparer.OrdinalIgnoreCase);
            }

            _importedComponentIds = parsed.ComponentIds.ToHashSet(StringComparer.OrdinalIgnoreCase);
            OnPropertyChanged(nameof(CommandPreviewText));

            Log(StudioLogLevel.Success, "Import",
                $"Imported '{Path.GetFileName(batFilePath)}': {parsed.ComponentIds.Length} component/workload IDs, Edition={parsed.DetectedEdition}.");

            if (_liveCatalog is null)
            {
                await RefreshAllAsync();
            }

            if (_liveCatalog is not null)
            {
                RunMigrationAnalysis(parsed.ComponentIds);
                RebuildMasterCatalog(_liveCatalog, _importedComponentIds);
            }
            else
            {
                PopulateOfflineImportedItems(parsed.ComponentIds);
            }

            SelectedNavIndex = 1; // Jump to Components & Drift to review imported IDs
        }
        catch (Exception ex)
        {
            Log(StudioLogLevel.Error, "Import", $"Failed to import script: {ex.Message}");
        }
    }

    public async Task ImportVsConfigAsync(string vsConfigPath)
    {
        try
        {
            var ids = VsConfigSerializer.ReadVsConfigComponents(vsConfigPath);
            _importedComponentIds = ids.ToHashSet(StringComparer.OrdinalIgnoreCase);
            OnPropertyChanged(nameof(CommandPreviewText));

            Log(StudioLogLevel.Success, "Import", $"Imported {ids.Length} IDs from '{Path.GetFileName(vsConfigPath)}'.");
            if (_liveCatalog is null)
            {
                await RefreshAllAsync();
            }

            if (_liveCatalog is not null)
            {
                RunMigrationAnalysis(ids);
                RebuildMasterCatalog(_liveCatalog, _importedComponentIds);
            }
            else
            {
                PopulateOfflineImportedItems(ids);
            }

            SelectedNavIndex = 1;
        }
        catch (Exception ex)
        {
            Log(StudioLogLevel.Error, "Import", $"Failed to import .vsconfig: {ex.Message}");
        }
    }

    public async Task ExportVsConfigAsync(string outputPath)
    {
        var ids = GetSelectedComponentIds();
        await VsConfigSerializer.WriteVsConfigAsync(outputPath, ids);
        Log(StudioLogLevel.Success, "Export", $"Exported {ids.Count} validated components to '{outputPath}'.");
        StatusMessage = $"Exported .vsconfig ({ids.Count} items).";
    }

    public async Task ExportSupportBundleAsync(string zipPath)
    {
        LogEntry[] snapshot;
        lock (_logBufferLock)
        {
            snapshot = [.. _allLogs];
        }

        var res = await DiagnosticsService.CreateSupportBundleAsync(LayoutPath, zipPath, snapshot);
        Log(StudioLogLevel.Success, "SupportBundle",
            $"Created support bundle '{Path.GetFileName(res.ZipPath)}' ({res.IncludedFileCount} files, {LayoutInspector.FormatBytes(res.ZipSizeBytes)}).");
        StatusMessage = $"Support bundle saved ({LayoutInspector.FormatBytes(res.ZipSizeBytes)}).";
    }

    public async Task RestoreSnapshotAsync(ConfigSnapshotEntry snapshot)
    {
        try
        {
            await using var lease = await _lockManager.AcquireAsync(LayoutPath);
            var restored = await _snapshotService.RestoreSnapshotAsync(LayoutPath, snapshot);
            Log(StudioLogLevel.Success, "Snapshot", $"Restored {restored} file(s) from snapshot '{snapshot.SnapshotId}'.");
            StatusMessage = $"Restored snapshot '{snapshot.SnapshotId}'.";
            await RefreshAllAsync();
        }
        catch (Exception ex)
        {
            Log(StudioLogLevel.Error, "Snapshot", $"Rollback failed: {ex.Message}");
        }
    }

    private async Task RunFullPipelineAsync()
    {
        _activeOperationCts?.Dispose();
        _activeOperationCts = new CancellationTokenSource();
        var ct = _activeOperationCts.Token;

        IsBusy = true;
        ProgressPercent = 5;
        LastExitCodeBanner = "Running: Initializing layout pipeline...";
        SelectedNavIndex = 3; // Switch to Activity Log

        try
        {
            var selectedIds = GetSelectedComponentIds();
            var selectedLangs = Languages.Where(l => l.IsSelected).Select(l => l.Code).ToImmutableArray();
            if (selectedLangs.IsEmpty) selectedLangs = ["en-US"];

            var options = new PipelineOptions(
                LayoutPath: LayoutPath,
                Channel: SelectedChannel,
                Edition: SelectedEdition,
                ComponentIds: [.. selectedIds],
                Languages: selectedLangs,
                IncludeRecommended: IncludeRecommended,
                IncludeOptional: IncludeOptional,
                Architecture: SelectedArchitecture,
                RefreshBootstrapper: RefreshBootstrapper,
                CreateConfigSnapshot: true,
                RunLayoutUpdate: true,
                KeepLayoutVersion: KeepLayoutVersion,
                RunOfficialClean: AutoCleanAfterUpdate,
                RunVerify: AutoVerifyAfterUpdate,
                RunFixOnVerifyFailure: AutoFixOnVerifyFailure,
                SyncResponseJsonAndOfflineKit: SyncOfflineKit,
                PassiveMode: PassiveMode);

            var progress = new Progress<(int Percent, string Stage)>(p =>
            {
                ProgressPercent = p.Percent;
                StatusMessage = p.Stage;
                LastExitCodeBanner = $"Running ({p.Percent}%): {p.Stage}";
            });

            var result = await _pipelineService.ExecuteAsync(_httpClient, options, _logChannel.Writer, progress, ct);
            LastExitCodeBanner = $"Exit Code {result.FinalExitCode} — {result.ExitCodeDetails.Title}: {result.ExitCodeDetails.Remediation}";
            StatusMessage = result.Summary;

            if (!result.Succeeded)
            {
                await ScanTempLogsAsync();
            }
        }
        catch (OperationCanceledException)
        {
            StatusMessage = "Operation canceled by user.";
            Log(StudioLogLevel.Warning, "Pipeline", StatusMessage);
        }
        catch (Exception ex)
        {
            StatusMessage = $"Pipeline error: {ex.Message}";
            Log(StudioLogLevel.Error, "Pipeline", ex.Message);
        }
        finally
        {
            IsBusy = false;
            await RefreshAllAsync();
        }
    }

    private async Task RunOfficialCleanOnlyAsync()
    {
        IsBusy = true;
        ProgressPercent = 25;
        LastExitCodeBanner = "Running: Official Microsoft --clean across archived catalogs...";
        StatusMessage = "Running official Microsoft --clean across archived catalogs...";
        SelectedNavIndex = 3;

        try
        {
            var res = await _pipelineService.RunOfficialCleanOnlyAsync(
                LayoutPath, SelectedChannel, SelectedEdition, PassiveMode, _logChannel.Writer);
            StatusMessage = res.Summary;
            LastExitCodeBanner = $"Clean Exit Code {res.ExitCode} — {res.Summary}";
            Log(res.Succeeded ? StudioLogLevel.Success : StudioLogLevel.Error, "Clean", res.Summary);
        }
        catch (Exception ex)
        {
            Log(StudioLogLevel.Error, "Clean", ex.Message);
        }
        finally
        {
            IsBusy = false;
            ProgressPercent = 100;
            await RefreshAllAsync();
        }
    }

    private async Task RunOrphanAuditAsync()
    {
        IsBusy = true;
        ProgressPercent = 30;
        StatusMessage = "Running parallel Deep Orphan Audit against active Catalog.json...";

        try
        {
            var report = await _orphanAuditor.AuditAsync(LayoutPath);
            Orphans.Clear();
            foreach (var orphan in report.Orphans) Orphans.Add(new SelectableOrphanItem(orphan));

            StatusMessage = $"Orphan Audit complete: {report.Orphans.Length} unreferenced folder(s) ({LayoutInspector.FormatBytes(report.TotalReclaimableBytes)} reclaimable).";
            Log(StudioLogLevel.Info, "OrphanAudit", StatusMessage);
        }
        catch (Exception ex)
        {
            StatusMessage = $"Orphan audit failed: {ex.Message}";
            Log(StudioLogLevel.Error, "OrphanAudit", ex.Message);
        }
        finally
        {
            IsBusy = false;
            ProgressPercent = 100;
        }
    }

    public Task DeleteSelectedOrphansAsync() => DeleteSelectedOrphansInternalAsync();

    public int GetSelectedOrphanCount() => Orphans.Count(o => o.IsSelected);

    public void NotifyStatus(string message) => StatusMessage = message;

    private async Task DeleteSelectedOrphansInternalAsync()
    {
        var chosen = Orphans.Where(o => o.IsSelected).Select(o => o.Entry).ToArray();
        if (chosen.Length == 0) return;

        IsBusy = true;
        StatusMessage = $"Deleting {chosen.Length} confirmed orphan folder(s)...";

        try
        {
            await using var lease = await _lockManager.AcquireAsync(LayoutPath);
            var (deleted, reclaimed, errors) = await _orphanAuditor.DeleteSelectedOrphansAsync(LayoutPath, chosen);
            Log(StudioLogLevel.Success, "OrphanPurge",
                $"Deleted {deleted} orphan folder(s), reclaimed {LayoutInspector.FormatBytes(reclaimed)}.");
            foreach (var err in errors) Log(StudioLogLevel.Warning, "OrphanPurge", err);
            Orphans.Clear();
        }
        catch (Exception ex)
        {
            Log(StudioLogLevel.Error, "OrphanPurge", ex.Message);
        }
        finally
        {
            IsBusy = false;
            await RefreshAllAsync();
        }
    }

    private async Task RunMaintenanceAsync(bool fix)
    {
        IsBusy = true;
        ProgressPercent = 20;
        var label = fix ? "Running --fix payload repair..." : "Running --verify integrity check...";
        LastExitCodeBanner = label;
        StatusMessage = label;
        SelectedNavIndex = 3;

        try
        {
            var options = new PipelineOptions(
                LayoutPath: LayoutPath,
                Channel: SelectedChannel,
                Edition: SelectedEdition,
                ComponentIds: ImmutableArray<string>.Empty,
                Languages: ["en-US"],
                IncludeRecommended: IncludeRecommended,
                IncludeOptional: IncludeOptional,
                Architecture: SelectedArchitecture,
                RefreshBootstrapper: false,
                CreateConfigSnapshot: false,
                RunLayoutUpdate: false,
                KeepLayoutVersion: false,
                RunOfficialClean: false,
                RunVerify: true,
                RunFixOnVerifyFailure: fix,
                SyncResponseJsonAndOfflineKit: false,
                PassiveMode: PassiveMode);

            var res = await _pipelineService.ExecuteAsync(_httpClient, options, _logChannel.Writer);
            StatusMessage = res.Summary;
            LastExitCodeBanner = $"Exit Code {res.FinalExitCode} — {res.ExitCodeDetails.Title}";
        }
        catch (Exception ex)
        {
            Log(StudioLogLevel.Error, "Verify", ex.Message);
        }
        finally
        {
            IsBusy = false;
        }
    }

    private async Task GenerateOfflineKitAsync()
    {
        try
        {
            await using var lease = await _lockManager.AcquireAsync(LayoutPath);
            var langs = Languages.Where(l => l.IsSelected).Select(l => l.Code).ToArray();
            var kit = await _offlineKitService.GenerateAsync(
                LayoutPath,
                SelectedChannel,
                SelectedEdition,
                langs.Length > 0 ? langs : ["en-US"],
                IncludeRecommended,
                removeOos: true);

            StatusMessage = $"Generated Offline-Install.cmd, Install-Certificates.ps1, and synced response.json.";
            Log(StudioLogLevel.Success, "OfflineKit", $"Written to '{Path.GetDirectoryName(kit.OfflineInstallScriptPath)}'.");
        }
        catch (Exception ex)
        {
            Log(StudioLogLevel.Error, "OfflineKit", ex.Message);
        }
    }

    private async Task ScanTempLogsAsync()
    {
        var findings = await DiagnosticsService.ScanRecentTempLogsAsync();
        DiagnosticFindings.Clear();
        foreach (var f in findings) DiagnosticFindings.Add(f);
        Log(StudioLogLevel.Info, "Diagnostics", $"Scanned %TEMP%\\dd_*.log — found {findings.Length} notable entry(s).");
    }

    private async Task SaveSettingsAsync()
    {
        var proxy = new ProxySettings(
            UseSystemProxy: UseSystemProxy,
            CustomProxyUrl: string.IsNullOrWhiteSpace(CustomProxyUrl) ? null : CustomProxyUrl.Trim(),
            Username: string.IsNullOrWhiteSpace(ProxyUsername) ? null : ProxyUsername.Trim(),
            Password: string.IsNullOrWhiteSpace(ProxyPassword) ? null : ProxyPassword,
            MaxRetries: Math.Clamp(MaxRetries, 0, 10));

        var settings = new AppSettings(
            DefaultLayoutPath: LayoutPath,
            PreferredChannelKey: SelectedChannel.Key,
            PreferredEdition: SelectedEdition,
            ThemeMode: ThemeMode,
            IncludeRecommended: IncludeRecommended,
            IncludeOptional: IncludeOptional,
            Architecture: SelectedArchitecture,
            SelectedLanguages: [.. Languages.Where(l => l.IsSelected).Select(l => l.Code)],
            SelectedComponentIds: [.. GetSelectedComponentIds()],
            AutoCleanAfterUpdate: AutoCleanAfterUpdate,
            AutoVerifyAfterUpdate: AutoVerifyAfterUpdate,
            AutoFixOnVerifyFailure: AutoFixOnVerifyFailure,
            KeepLayoutVersion: KeepLayoutVersion,
            Proxy: proxy);

        await VsConfigSerializer.SaveSettingsAsync(_settingsPath, settings);

        var oldClient = Interlocked.Exchange(ref _httpClient, ResilientHttpClientFactory.Create(proxy));
        oldClient.Dispose();

        StatusMessage = "Settings & Enterprise Proxy configuration saved.";
        Log(StudioLogLevel.Success, "Settings", StatusMessage);
    }

    private void ToggleTheme()
    {
        ThemeMode = string.Equals(ThemeMode, "Light", StringComparison.OrdinalIgnoreCase) ? "Dark" : "Light";
        App.ApplyTheme(ThemeMode);
    }

    private void CancelActiveOperation()
    {
        _activeOperationCts?.Cancel();
        _refreshCoordinator.CancelActive();
        Log(StudioLogLevel.Warning, "Control", "Cancellation requested...");
    }

    private void RunMigrationAnalysis(IEnumerable<string> ids)
    {
        if (_liveCatalog is null) return;
        _lastMigrationReport = MigrationResolver.Analyze(ids, _liveCatalog, IncludeRecommended, IncludeOptional);

        MigrationItems.Clear();
        foreach (var item in _lastMigrationReport.Items.OrderBy(i => i.Status == MigrationStatus.Valid ? 1 : 0))
        {
            MigrationItems.Add(item);
        }

        DriftIssueCount = _lastMigrationReport.DriftedCount +
                          _lastMigrationReport.RemovedCount +
                          _lastMigrationReport.OutOfSupportCount;
    }

    private void ApplyAutoMigration()
    {
        if (_lastMigrationReport is null || _liveCatalog is null) return;
        var migrated = MigrationResolver.ApplyAutoMigration(_lastMigrationReport, stripRedundant: true, removeOutOfSupport: true);
        var set = migrated.ToHashSet(StringComparer.OrdinalIgnoreCase);
        RebuildMasterCatalog(_liveCatalog, set);
        RunMigrationAnalysis(migrated);

        StatusMessage = $"Auto-migration applied: {migrated.Length} clean, validated workload/component IDs active.";
        Log(StudioLogLevel.Success, "Migration", StatusMessage);
    }

    private void RebuildMasterCatalog(CatalogSnapshot catalog, HashSet<string> selectedIds)
    {
        _masterCatalogItems.Clear();
        foreach (var pkg in catalog.Workloads)
            AddCatalogItem(pkg, selectedIds.Contains(pkg.Id));
        foreach (var pkg in catalog.ComponentGroups)
            AddCatalogItem(pkg, selectedIds.Contains(pkg.Id));
        foreach (var pkg in catalog.Components)
            AddCatalogItem(pkg, selectedIds.Contains(pkg.Id));

        ApplyCatalogFilter();
    }

    private void AddCatalogItem(CatalogPackage pkg, bool isSelected)
    {
        var item = new SelectableCatalogItem(pkg, isSelected);
        item.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(SelectableCatalogItem.IsSelected))
            {
                OnPropertyChanged(nameof(CommandPreviewText));
            }
        };
        _masterCatalogItems.Add(item);
    }

    private void ApplyCatalogFilter()
    {
        FilteredCatalogItems.Clear();
        var query = CatalogSearchText.Trim();

        foreach (var item in _masterCatalogItems)
        {
            var typeMatch = CatalogTypeFilter switch
            {
                "Workloads" => item.Package.IsWorkload,
                "Groups" => item.Package.IsComponentGroup,
                "Components" => item.Package.IsComponent,
                "Selected" => item.IsSelected,
                _ => true
            };

            if (!typeMatch) continue;

            if (query.Length > 0 &&
                !item.Id.Contains(query, StringComparison.OrdinalIgnoreCase) &&
                !item.DisplayName.Contains(query, StringComparison.OrdinalIgnoreCase) &&
                !item.Category.Contains(query, StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            FilteredCatalogItems.Add(item);
        }
    }

    private void PopulateOfflineImportedItems(IEnumerable<string> ids)
    {
        MigrationItems.Clear();
        foreach (var id in ids)
        {
            MigrationItems.Add(new ComponentMigrationItem(
                OriginalId: id,
                Status: MigrationStatus.Valid,
                SuggestedReplacementId: null,
                DisplayName: id,
                Reason: "Imported offline — click Refresh Online to validate against live catalog."));
        }
    }

    private void ClearLogs()
    {
        lock (_logBufferLock)
        {
            _allLogs.Clear();
        }
        ConsoleLogs.Clear();
        StatusMessage = "Activity log cleared.";
    }

    private void CopyLogsToClipboard()
    {
        var lines = ConsoleLogs.Select(e =>
            $"{e.TimestampLocal:HH:mm:ss}  {e.LevelTag,-5}  [{e.Source}] {(ShowVerboseLogs && e.RawMessage is not null ? e.RawMessage : e.Message)}");
        var text = string.Join(Environment.NewLine, lines);
        if (!string.IsNullOrEmpty(text))
        {
            Clipboard.SetText(text);
            StatusMessage = $"Copied {ConsoleLogs.Count} log line(s) to clipboard.";
        }
    }

    private bool MatchesLogFilter(LogEntry entry)
    {
        if (!ShowVerboseLogs && entry.IsVerbose) return false;
        if (ErrorsOnlyLogs && entry.Level is not (StudioLogLevel.Error or StudioLogLevel.Warning)) return false;

        var q = LogSearchText.Trim();
        if (q.Length > 0)
        {
            var body = ShowVerboseLogs && entry.RawMessage is not null ? entry.RawMessage : entry.Message;
            return body.Contains(q, StringComparison.OrdinalIgnoreCase) ||
                   entry.Source.Contains(q, StringComparison.OrdinalIgnoreCase);
        }

        return true;
    }

    private void ApplyLogFilter()
    {
        LogEntry[] snapshot;
        lock (_logBufferLock)
        {
            snapshot = [.. _allLogs];
        }

        ConsoleLogs.Clear();
        foreach (var entry in snapshot)
        {
            if (MatchesLogFilter(entry))
            {
                ConsoleLogs.Add(entry);
            }
        }
    }

    public void SaveSettingsOnClose()
    {
        try
        {
            var proxy = new ProxySettings(
                UseSystemProxy: UseSystemProxy,
                CustomProxyUrl: string.IsNullOrWhiteSpace(CustomProxyUrl) ? null : CustomProxyUrl.Trim(),
                Username: string.IsNullOrWhiteSpace(ProxyUsername) ? null : ProxyUsername.Trim(),
                Password: string.IsNullOrWhiteSpace(ProxyPassword) ? null : ProxyPassword,
                MaxRetries: Math.Clamp(MaxRetries, 0, 10));

            var settings = new AppSettings(
                DefaultLayoutPath: LayoutPath,
                PreferredChannelKey: SelectedChannel.Key,
                PreferredEdition: SelectedEdition,
                ThemeMode: ThemeMode,
                IncludeRecommended: IncludeRecommended,
                IncludeOptional: IncludeOptional,
                Architecture: SelectedArchitecture,
                SelectedLanguages: [.. Languages.Where(l => l.IsSelected).Select(l => l.Code)],
                SelectedComponentIds: [.. GetSelectedComponentIds()],
                AutoCleanAfterUpdate: AutoCleanAfterUpdate,
                AutoVerifyAfterUpdate: AutoVerifyAfterUpdate,
                AutoFixOnVerifyFailure: AutoFixOnVerifyFailure,
                KeepLayoutVersion: KeepLayoutVersion,
                Proxy: proxy);

            VsConfigSerializer.SaveSettingsAsync(_settingsPath, settings).GetAwaiter().GetResult();
        }
        catch
        {
            // Never block window close on settings persistence failure.
        }
    }

    private List<string> GetSelectedComponentIds()
    {
        if (_masterCatalogItems.Count > 0)
        {
            return _masterCatalogItems.Where(i => i.IsSelected).Select(i => i.Id).ToList();
        }

        return [.. _importedComponentIds];
    }

    private void ValidatePathHealth()
    {
        var len = LayoutPath?.Trim().Length ?? 0;
        IsPathHealthy = len > 0 && len < LayoutInspector.MaxRecommendedPathLength;
        PathHealthText = IsPathHealthy
            ? $"Path OK ({len}/79 chars)"
            : $"Path too long ({len} chars — Microsoft requires < 80)";
    }

    private void Log(StudioLogLevel level, string source, string message) =>
        _logChannel.Writer.TryWrite(new LogEntry(DateTimeOffset.UtcNow, level, source, message));

    /// <summary>
    /// Single-consumer throttled log pump batching background log bursts onto the WPF Dispatcher
    /// every 80 ms so high-throughput stdout/stderr never stalls UI rendering.
    /// </summary>
    private async Task PumpLogsToUiAsync(CancellationToken ct)
    {
        var batch = new List<LogEntry>(128);
        try
        {
            while (await _logChannel.Reader.WaitToReadAsync(ct).ConfigureAwait(false))
            {
                batch.Clear();
                while (batch.Count < 128 && _logChannel.Reader.TryRead(out var entry))
                {
                    batch.Add(entry);
                }

                if (batch.Count == 0) continue;

                lock (_logBufferLock)
                {
                    _allLogs.AddRange(batch);
                    if (_allLogs.Count > 5000)
                    {
                        _allLogs.RemoveRange(0, _allLogs.Count - 5000);
                    }
                }

                var dispatcher = Application.Current?.Dispatcher;
                if (dispatcher is null || dispatcher.HasShutdownStarted || dispatcher.HasShutdownFinished)
                {
                    break;
                }

                var toAdd = batch.ToArray();
                await dispatcher.InvokeAsync(() =>
                {
                    foreach (var item in toAdd)
                    {
                        if (!MatchesLogFilter(item)) continue;
                        ConsoleLogs.Add(item);
                        if (ConsoleLogs.Count > 1500)
                        {
                            ConsoleLogs.RemoveAt(0);
                        }
                    }
                });

                await Task.Delay(80, ct).ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException)
        {
            // Normal shutdown.
        }
    }

    public void Dispose()
    {
        _localScanDebounceCts?.Cancel();
        _localScanDebounceCts?.Dispose();
        _logPumpCts.Cancel();
        _logChannel.Writer.TryComplete();
        _activeOperationCts?.Cancel();
        _activeOperationCts?.Dispose();
        _refreshCoordinator.Dispose();
        _lockManager.Dispose();
        _httpClient.Dispose();
        _logPumpCts.Dispose();
    }
}

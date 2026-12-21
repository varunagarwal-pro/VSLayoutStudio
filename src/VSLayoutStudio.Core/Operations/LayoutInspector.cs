using System.Collections.Concurrent;
using System.Collections.Immutable;
using System.Diagnostics;
using System.Security.Principal;
using System.Text.Json;
using VSLayoutStudio.Core.Models;
using VSLayoutStudio.Core.Network;
using VSLayoutStudio.Core.Parsing;

namespace VSLayoutStudio.Core.Operations;

public sealed class LayoutInspector
{
    public const int MaxRecommendedPathLength = 80;

    private static readonly string[] BlockingProcessNames =
    [
        "devenv",
        "vs_installer",
        "vs_installershell",
        "setup",
        "vs_enterprise",
        "vs_professional",
        "vs_community",
        "vs_buildtools"
    ];

    public async Task<LayoutState> InspectAsync(
        string layoutPath,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(layoutPath);
        var trimmedPath = layoutPath.Trim();
        var pathLen = trimmedPath.Length;
        var isPathValid = pathLen > 0 && pathLen < MaxRecommendedPathLength;
        var exists = Directory.Exists(trimmedPath);
        var freeDiskBytes = GetFreeDiskSpace(trimmedPath);

        if (!exists)
        {
            return new LayoutState(
                LayoutPath: trimmedPath,
                Exists: false,
                IsPathLengthValid: isPathValid,
                PathLength: pathLen,
                DetectedChannelId: null,
                DetectedEdition: null,
                LocalProductVersion: null,
                LocalBuildVersion: null,
                BootstrapperPath: null,
                BootstrapperVersion: null,
                BootstrapperSignatureValid: false,
                TotalSizeBytes: 0,
                FreeDiskSpaceBytes: freeDiskBytes,
                TotalPackageFolders: 0,
                Archives: ImmutableArray<ArchiveSnapshot>.Empty,
                ConfiguredComponentIds: ImmutableArray<string>.Empty,
                ConfiguredLanguages: ImmutableArray<string>.Empty,
                HasLayoutJson: false,
                HasResponseJson: false,
                HasLayoutVsConfig: false,
                HasCertificatesFolder: false);
        }

        // Run independent inspections concurrently across cores.
        var sizeTask = ComputeDirectorySizeParallelAsync(trimmedPath, cancellationToken);
        var archivesTask = ScanArchivesParallelAsync(trimmedPath, cancellationToken);
        var metadataTask = Task.Run(() => ReadLayoutMetadata(trimmedPath), cancellationToken);

        await Task.WhenAll(sizeTask, archivesTask, metadataTask).ConfigureAwait(false);

        var (totalBytes, totalPackageFolders) = await sizeTask.ConfigureAwait(false);
        var archives = await archivesTask.ConfigureAwait(false);
        var meta = await metadataTask.ConfigureAwait(false);

        return new LayoutState(
            LayoutPath: trimmedPath,
            Exists: true,
            IsPathLengthValid: isPathValid,
            PathLength: pathLen,
            DetectedChannelId: meta.ChannelId,
            DetectedEdition: meta.Edition,
            LocalProductVersion: meta.ProductVersion,
            LocalBuildVersion: meta.BuildVersion,
            BootstrapperPath: meta.BootstrapperPath,
            BootstrapperVersion: meta.BootstrapperVersion,
            BootstrapperSignatureValid: meta.BootstrapperSignatureValid,
            TotalSizeBytes: totalBytes,
            FreeDiskSpaceBytes: freeDiskBytes,
            TotalPackageFolders: totalPackageFolders,
            Archives: archives,
            ConfiguredComponentIds: meta.ComponentIds,
            ConfiguredLanguages: meta.Languages,
            HasLayoutJson: File.Exists(Path.Combine(trimmedPath, "layout.json")),
            HasResponseJson: File.Exists(Path.Combine(trimmedPath, "response.json")),
            HasLayoutVsConfig: File.Exists(Path.Combine(trimmedPath, "layout.vsconfig")),
            HasCertificatesFolder: Directory.Exists(Path.Combine(trimmedPath, "certificates")));
    }

    public async Task<PreflightDiffReport> BuildPreflightDiffAsync(
        LayoutState localState,
        CatalogSnapshot liveCatalog,
        CancellationToken cancellationToken = default,
        IReadOnlySet<string>? selectedComponentIds = null)
    {
        ArgumentNullException.ThrowIfNull(localState);
        ArgumentNullException.ThrowIfNull(liveCatalog);

        var blockingProcs = DetectBlockingProcesses();
        var isElevated = IsProcessElevated();
        var warnings = ImmutableArray.CreateBuilder<string>();

        if (!localState.IsPathLengthValid)
        {
            warnings.Add($"Layout path length is {localState.PathLength} characters. Microsoft requires fewer than {MaxRecommendedPathLength} characters.");
        }

        if (!isElevated)
        {
            warnings.Add("Application is not running elevated. Visual Studio bootstrapper layout operations typically require Administrator privileges (exit code 740).");
        }

        if (blockingProcs.Length > 0)
        {
            warnings.Add($"Active Visual Studio / Installer processes detected: {string.Join(", ", blockingProcs)}. Close them before updating.");
        }

        var localCatalogPath = Path.Combine(localState.LayoutPath, "Catalog.json");
        int addedCount = 0, updatedCount = 0, obsoletedCount = 0;
        long estimatedDownloadBytes = 0;
        long estimatedReclaimableBytes = localState.Archives.Sum(a => a.FolderSizeBytes);

        if (localState.Exists && File.Exists(localCatalogPath))
        {
            var localCatalog = await Task.Run(() => ManifestService.ParseCatalogFile(localCatalogPath), cancellationToken)
                .ConfigureAwait(false);

            var localById = localCatalog.AllPackages
                .GroupBy(p => p.Id, StringComparer.OrdinalIgnoreCase)
                .ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);

            var liveById = liveCatalog.AllPackages
                .GroupBy(p => p.Id, StringComparer.OrdinalIgnoreCase)
                .ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);

            // Scope estimates to the active component selection when known, falling back to full catalog.
            var scopedIds = selectedComponentIds is { Count: > 0 }
                ? ExpandWithDependencies(selectedComponentIds, liveCatalog)
                : null;

            foreach (var (id, livePkg) in liveById)
            {
                if (scopedIds is not null && !scopedIds.Contains(id))
                {
                    continue;
                }

                if (!localById.TryGetValue(id, out var localPkg))
                {
                    addedCount++;
                    estimatedDownloadBytes += livePkg.EstimatedPayloadBytes;
                }
                else if (!string.Equals(localPkg.Version, livePkg.Version, StringComparison.OrdinalIgnoreCase))
                {
                    updatedCount++;
                    estimatedDownloadBytes += livePkg.EstimatedPayloadBytes;
                    estimatedReclaimableBytes += localPkg.EstimatedPayloadBytes;
                }
            }

            foreach (var (id, localPkg) in localById)
            {
                if (scopedIds is not null && !scopedIds.Contains(id))
                {
                    continue;
                }

                if (!liveById.ContainsKey(id))
                {
                    obsoletedCount++;
                    estimatedReclaimableBytes += localPkg.EstimatedPayloadBytes;
                }
            }
        }
        else
        {
            addedCount = liveCatalog.AllPackages.Length;
            // Conservative estimate for a partial enterprise layout (~25 GB) when creating from scratch
            estimatedDownloadBytes = Math.Min(
                liveCatalog.AllPackages.Sum(p => p.EstimatedPayloadBytes),
                28L * 1024 * 1024 * 1024);
        }

        // Require at least 20% headroom above estimated download (or 5 GB minimum)
        var requiredHeadroom = Math.Max(5L * 1024 * 1024 * 1024, (long)(estimatedDownloadBytes * 1.2));
        var hasSufficientDisk = localState.FreeDiskSpaceBytes <= 0 || localState.FreeDiskSpaceBytes >= requiredHeadroom;
        if (!hasSufficientDisk)
        {
            warnings.Add($"Low disk space: {FormatBytes(localState.FreeDiskSpaceBytes)} free, recommended at least {FormatBytes(requiredHeadroom)}.");
        }

        return new PreflightDiffReport(
            IsPathValid: localState.IsPathLengthValid,
            IsElevated: isElevated,
            HasRunningVsProcesses: blockingProcs.Length > 0,
            RunningBlockingProcesses: blockingProcs,
            LocalVersion: localState.LocalProductVersion,
            OnlineVersion: liveCatalog.ChannelInfo.ProductDisplayVersion,
            AddedPackageCount: addedCount,
            UpdatedPackageCount: updatedCount,
            ObsoletedPackageCount: obsoletedCount,
            EstimatedDownloadBytes: estimatedDownloadBytes,
            EstimatedReclaimableBytes: estimatedReclaimableBytes,
            FreeDiskSpaceBytes: localState.FreeDiskSpaceBytes,
            HasSufficientDiskSpace: hasSufficientDisk,
            Warnings: warnings.ToImmutable());
    }

    public static async Task<(long TotalBytes, int PackageFolderCount)> ComputeDirectorySizeParallelAsync(
        string rootDirectory,
        CancellationToken cancellationToken = default)
    {
        if (!Directory.Exists(rootDirectory))
        {
            return (0, 0);
        }

        long totalBytes = 0;
        var rootFiles = SafeEnumerateFiles(rootDirectory);
        foreach (var file in rootFiles)
        {
            try { totalBytes += new FileInfo(file).Length; } catch { /* ignore transient lock */ }
        }

        var topDirs = SafeEnumerateDirectories(rootDirectory);
        var packageFolderCount = 0;

        await Parallel.ForEachAsync(
            topDirs,
            new ParallelOptions
            {
                MaxDegreeOfParallelism = Math.Max(2, Environment.ProcessorCount),
                CancellationToken = cancellationToken
            },
            (dir, ct) =>
            {
                var dirName = Path.GetFileName(dir);
                if (!string.Equals(dirName, "Archive", StringComparison.OrdinalIgnoreCase) &&
                    !string.Equals(dirName, "certificates", StringComparison.OrdinalIgnoreCase) &&
                    !dirName.StartsWith('.'))
                {
                    Interlocked.Increment(ref packageFolderCount);
                }

                long dirBytes = 0;
                foreach (var file in SafeEnumerateFilesRecursive(dir))
                {
                    ct.ThrowIfCancellationRequested();
                    try { dirBytes += new FileInfo(file).Length; } catch { /* ignore */ }
                }

                Interlocked.Add(ref totalBytes, dirBytes);
                return ValueTask.CompletedTask;
            }).ConfigureAwait(false);

        return (Interlocked.Read(ref totalBytes), Volatile.Read(ref packageFolderCount));
    }

    public static async Task<ImmutableArray<ArchiveSnapshot>> ScanArchivesParallelAsync(
        string layoutPath,
        CancellationToken cancellationToken = default)
    {
        var archiveRoot = Path.Combine(layoutPath, "Archive");
        if (!Directory.Exists(archiveRoot))
        {
            return ImmutableArray<ArchiveSnapshot>.Empty;
        }

        var guidDirs = SafeEnumerateDirectories(archiveRoot);
        var results = new ConcurrentBag<ArchiveSnapshot>();

        await Parallel.ForEachAsync(
            guidDirs,
            new ParallelOptions
            {
                MaxDegreeOfParallelism = Math.Max(2, Environment.ProcessorCount),
                CancellationToken = cancellationToken
            },
            async (guidDir, ct) =>
            {
                var catalogPath = Path.Combine(guidDir, "Catalog.json");
                if (!File.Exists(catalogPath))
                {
                    return;
                }

                var versionPath = Path.Combine(guidDir, "version.txt");
                var version = File.Exists(versionPath)
                    ? (await File.ReadAllTextAsync(versionPath, ct).ConfigureAwait(false)).Trim()
                    : "Unknown";

                long folderBytes = 0;
                foreach (var f in SafeEnumerateFilesRecursive(guidDir))
                {
                    try { folderBytes += new FileInfo(f).Length; } catch { }
                }

                var lastWrite = Directory.GetLastWriteTimeUtc(guidDir);
                results.Add(new ArchiveSnapshot(
                    GuidFolderName: Path.GetFileName(guidDir),
                    CatalogJsonPath: catalogPath,
                    Version: version,
                    LastModifiedUtc: new DateTimeOffset(lastWrite, TimeSpan.Zero),
                    FolderSizeBytes: folderBytes));
            }).ConfigureAwait(false);

        return [.. results.OrderByDescending(a => a.LastModifiedUtc)];
    }

    public static bool IsProcessElevated()
    {
        if (!OperatingSystem.IsWindows())
        {
            return false;
        }
        try
        {
            using var identity = WindowsIdentity.GetCurrent();
            var principal = new WindowsPrincipal(identity);
            return principal.IsInRole(WindowsBuiltInRole.Administrator);
        }
        catch
        {
            return false;
        }
    }

    public static ImmutableArray<string> DetectBlockingProcesses()
    {
        var found = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var name in BlockingProcessNames)
        {
            try
            {
                var procs = Process.GetProcessesByName(name);
                if (procs.Length > 0)
                {
                    found.Add(name);
                    foreach (var p in procs) p.Dispose();
                }
            }
            catch
            {
                // Ignore inaccessible processes
            }
        }
        return [.. found.OrderBy(n => n, StringComparer.OrdinalIgnoreCase)];
    }

    public static string FormatBytes(long bytes)
    {
        string[] units = ["B", "KB", "MB", "GB", "TB"];
        double value = Math.Max(0, bytes);
        var idx = 0;
        while (value >= 1024 && idx < units.Length - 1)
        {
            value /= 1024;
            idx++;
        }
        return $"{value:0.##} {units[idx]}";
    }

    private static LayoutMetadata ReadLayoutMetadata(string layoutPath)
    {
        string? channelId = null;
        string? productVersion = null;
        string? buildVersion = null;
        VsEdition? edition = null;
        ImmutableArray<string> componentIds = ImmutableArray<string>.Empty;
        ImmutableArray<string> languages = ImmutableArray<string>.Empty;

        var layoutJsonPath = Path.Combine(layoutPath, "layout.json");
        if (File.Exists(layoutJsonPath))
        {
            var (comps, langs, chId, prodId) = VsConfigSerializer.ReadLayoutJson(layoutJsonPath);
            componentIds = comps;
            languages = langs;
            channelId = chId;
            edition = DetectEditionFromProductId(prodId);
        }

        var vsConfigPath = Path.Combine(layoutPath, "layout.vsconfig");
        if (File.Exists(vsConfigPath))
        {
            var vsConfigComps = VsConfigSerializer.ReadVsConfigComponents(vsConfigPath);
            if (!vsConfigComps.IsEmpty)
            {
                componentIds = vsConfigComps;
            }
        }

        var channelManifestPath = Path.Combine(layoutPath, "ChannelManifest.json");
        if (File.Exists(channelManifestPath))
        {
            try
            {
                using var doc = JsonDocument.Parse(File.ReadAllText(channelManifestPath));
                if (doc.RootElement.TryGetProperty("info", out var info))
                {
                    channelId ??= info.TryGetProperty("id", out var idEl) ? idEl.GetString() : null;
                    productVersion = info.TryGetProperty("productDisplayVersion", out var pdv) ? pdv.GetString() : null;
                    buildVersion = info.TryGetProperty("buildVersion", out var bv) ? bv.GetString() : null;
                }
            }
            catch
            {
                // Non-fatal if local manifest is corrupted; --verify/--fix will catch it.
            }
        }

        string? bootstrapperPath = null;
        var candidates = new (string FileName, VsEdition Edition)[]
        {
            ("vs_enterprise.exe", VsEdition.Enterprise),
            ("vs_professional.exe", VsEdition.Professional),
            ("vs_community.exe", VsEdition.Community),
            ("vs_buildtools.exe", VsEdition.BuildTools)
        };

        foreach (var (fileName, candEdition) in candidates)
        {
            var candidatePath = Path.Combine(layoutPath, fileName);
            if (File.Exists(candidatePath))
            {
                bootstrapperPath = candidatePath;
                edition ??= candEdition;
                break;
            }
        }

        var bootstrapperVersion = bootstrapperPath is not null
            ? BootstrapperService.ReadFileVersion(bootstrapperPath)
            : null;
        var sigValid = bootstrapperPath is not null &&
                       BootstrapperService.VerifyAuthenticodeSignature(bootstrapperPath);

        return new LayoutMetadata(
            channelId,
            edition,
            productVersion,
            buildVersion,
            bootstrapperPath,
            bootstrapperVersion,
            sigValid,
            componentIds,
            languages);
    }

    private static VsEdition? DetectEditionFromProductId(string? productId)
    {
        if (string.IsNullOrWhiteSpace(productId)) return null;
        if (productId.Contains("Enterprise", StringComparison.OrdinalIgnoreCase)) return VsEdition.Enterprise;
        if (productId.Contains("Professional", StringComparison.OrdinalIgnoreCase)) return VsEdition.Professional;
        if (productId.Contains("Community", StringComparison.OrdinalIgnoreCase)) return VsEdition.Community;
        if (productId.Contains("BuildTools", StringComparison.OrdinalIgnoreCase)) return VsEdition.BuildTools;
        return null;
    }

    private static long GetFreeDiskSpace(string path)
    {
        try
        {
            var root = Path.GetPathRoot(Path.GetFullPath(path));
            if (string.IsNullOrWhiteSpace(root)) return -1;
            var drive = new DriveInfo(root);
            return drive.IsReady ? drive.AvailableFreeSpace : -1;
        }
        catch
        {
            return -1;
        }
    }

    private static HashSet<string> ExpandWithDependencies(
        IReadOnlySet<string> roots,
        CatalogSnapshot catalog)
    {
        var expanded = new HashSet<string>(roots, StringComparer.OrdinalIgnoreCase);
        var queue = new Queue<string>(roots);

        while (queue.Count > 0)
        {
            var id = queue.Dequeue();
            if (!catalog.SelectableById.TryGetValue(id, out var pkg))
            {
                continue;
            }

            foreach (var dep in pkg.Dependencies)
            {
                if (expanded.Add(dep.TargetId))
                {
                    queue.Enqueue(dep.TargetId);
                }
            }
        }

        return expanded;
    }

    private static IEnumerable<string> SafeEnumerateFiles(string dir)
    {
        try { return Directory.EnumerateFiles(dir); }
        catch { return []; }
    }

    private static IEnumerable<string> SafeEnumerateDirectories(string dir)
    {
        try { return Directory.EnumerateDirectories(dir); }
        catch { return []; }
    }

    private static IEnumerable<string> SafeEnumerateFilesRecursive(string dir)
    {
        try
        {
            return Directory.EnumerateFiles(dir, "*", new EnumerationOptions
            {
                RecurseSubdirectories = true,
                IgnoreInaccessible = true
            });
        }
        catch
        {
            return [];
        }
    }

    private sealed record LayoutMetadata(
        string? ChannelId,
        VsEdition? Edition,
        string? ProductVersion,
        string? BuildVersion,
        string? BootstrapperPath,
        string? BootstrapperVersion,
        bool BootstrapperSignatureValid,
        ImmutableArray<string> ComponentIds,
        ImmutableArray<string> Languages);
}

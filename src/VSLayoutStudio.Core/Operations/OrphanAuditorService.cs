using System.Collections.Concurrent;
using System.Collections.Immutable;
using VSLayoutStudio.Core.Models;
using VSLayoutStudio.Core.Network;

namespace VSLayoutStudio.Core.Operations;

/// <summary>
/// Performs a multi-core parallel Deep Orphan Audit by cross-checking every package directory
/// in the layout folder against the active Catalog.json. Always supports dry-run inspection
/// before any deletion occurs.
/// </summary>
public sealed class OrphanAuditorService
{
    private static readonly HashSet<string> ReservedSystemFolders = new(StringComparer.OrdinalIgnoreCase)
    {
        "Archive",
        "certificates",
        ConfigSnapshotService.SnapshotRootFolderName
    };

    public async Task<OrphanAuditReport> AuditAsync(
        string layoutPath,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(layoutPath);

        var activeCatalogPath = Path.Combine(layoutPath, "Catalog.json");
        if (!File.Exists(activeCatalogPath))
        {
            throw new FileNotFoundException(
                $"Active Catalog.json was not found in '{layoutPath}'. Run a layout update before running an orphan audit.",
                activeCatalogPath);
        }

        var catalog = await Task.Run(() => ManifestService.ParseCatalogFile(activeCatalogPath), cancellationToken)
            .ConfigureAwait(false);

        // Also match by package ID prefix for folders whose optional attributes vary slightly
        var validPackageIds = catalog.AllPackages
            .Select(p => p.Id)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);

        var directories = Directory.EnumerateDirectories(layoutPath).ToArray();
        var orphans = new ConcurrentBag<OrphanEntry>();
        var scannedCount = 0;

        await Parallel.ForEachAsync(
            directories,
            new ParallelOptions
            {
                MaxDegreeOfParallelism = Math.Max(2, Environment.ProcessorCount),
                CancellationToken = cancellationToken
            },
            (dir, ct) =>
            {
                var folderName = Path.GetFileName(dir);
                if (ReservedSystemFolders.Contains(folderName) || folderName.StartsWith('.'))
                {
                    return ValueTask.CompletedTask;
                }

                Interlocked.Increment(ref scannedCount);

                // Exact canonical folder match in active Catalog.json
                if (catalog.ValidPackageFolderKeys.Contains(folderName))
                {
                    return ValueTask.CompletedTask;
                }

                // Extract base ID before ",version="
                var commaIdx = folderName.IndexOf(",version=", StringComparison.OrdinalIgnoreCase);
                var baseId = commaIdx > 0 ? folderName[..commaIdx] : folderName;

                var reason = validPackageIds.Contains(baseId)
                    ? "Superseded version not referenced by active Catalog.json."
                    : "Package ID not present in active Catalog.json (removed or orphaned).";

                long bytes = 0;
                try
                {
                    foreach (var f in Directory.EnumerateFiles(dir, "*", new EnumerationOptions
                    {
                        RecurseSubdirectories = true,
                        IgnoreInaccessible = true
                    }))
                    {
                        ct.ThrowIfCancellationRequested();
                        try { bytes += new FileInfo(f).Length; } catch { }
                    }
                }
                catch { /* ignore */ }

                orphans.Add(new OrphanEntry(
                    FolderName: folderName,
                    FullPath: dir,
                    SizeBytes: bytes,
                    LastModifiedUtc: new DateTimeOffset(Directory.GetLastWriteTimeUtc(dir), TimeSpan.Zero),
                    Reason: reason));

                return ValueTask.CompletedTask;
            }).ConfigureAwait(false);

        return new OrphanAuditReport(
            ScannedAtUtc: DateTimeOffset.UtcNow,
            TotalDirectoriesScanned: Volatile.Read(ref scannedCount),
            Orphans: [.. orphans.OrderByDescending(o => o.SizeBytes)]);
    }

    public async Task<(int DeletedCount, long ReclaimedBytes, ImmutableArray<string> Errors)> DeleteSelectedOrphansAsync(
        string layoutPath,
        IEnumerable<OrphanEntry> selectedOrphans,
        CancellationToken cancellationToken = default)
    {
        var normalizedRoot = Path.GetFullPath(layoutPath)
            .TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar) + Path.DirectorySeparatorChar;

        var deleted = 0;
        long reclaimed = 0;
        var errors = new ConcurrentBag<string>();

        await Parallel.ForEachAsync(
            selectedOrphans,
            new ParallelOptions
            {
                MaxDegreeOfParallelism = Math.Max(2, Environment.ProcessorCount),
                CancellationToken = cancellationToken
            },
            (entry, _) =>
            {
                var fullPath = Path.GetFullPath(entry.FullPath);

                // Safety guardrail: strictly refuse deleting anything outside the layout directory.
                if (!fullPath.StartsWith(normalizedRoot, StringComparison.OrdinalIgnoreCase) ||
                    ReservedSystemFolders.Contains(entry.FolderName))
                {
                    errors.Add($"Skipped protected path: {entry.FolderName}");
                    return ValueTask.CompletedTask;
                }

                try
                {
                    if (Directory.Exists(fullPath))
                    {
                        Directory.Delete(fullPath, recursive: true);
                        Interlocked.Increment(ref deleted);
                        Interlocked.Add(ref reclaimed, entry.SizeBytes);
                    }
                }
                catch (Exception ex)
                {
                    errors.Add($"Failed to delete '{entry.FolderName}': {ex.Message}");
                }

                return ValueTask.CompletedTask;
            }).ConfigureAwait(false);

        return (Volatile.Read(ref deleted), Interlocked.Read(ref reclaimed), [.. errors]);
    }
}

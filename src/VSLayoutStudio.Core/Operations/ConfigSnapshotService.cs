using System.Collections.Immutable;
using System.Text.RegularExpressions;
using VSLayoutStudio.Core.Concurrency;
using VSLayoutStudio.Core.Models;

namespace VSLayoutStudio.Core.Operations;

/// <summary>
/// Creates timestamped rollback snapshots of critical layout configuration files
/// (layout.json, response.json, layout.vsconfig, ChannelManifest.json) AND preserves
/// pre-update Catalog.json copies in old_catalogs/ so --clean succeeds even if
/// Visual Studio's Archive\GUID folder is missing or a prior clean needs retrying.
/// </summary>
public sealed partial class ConfigSnapshotService
{
    public const string SnapshotRootFolderName = ".vslm-backups";
    public const string OldCatalogsSubfolderName = "old_catalogs";

    private static readonly string[] TrackedFiles =
    [
        "layout.json",
        "response.json",
        "layout.vsconfig",
        "ChannelManifest.json"
    ];

    public async Task<ConfigSnapshotEntry?> CreateSnapshotAsync(
        string layoutPath,
        int maxSnapshotsToKeep = 15,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(layoutPath);
        if (!Directory.Exists(layoutPath))
        {
            return null;
        }

        var existingTracked = TrackedFiles
            .Select(f => (FileName: f, FullPath: Path.Combine(layoutPath, f)))
            .Where(x => File.Exists(x.FullPath))
            .ToArray();

        if (existingTracked.Length == 0)
        {
            return null;
        }

        var now = DateTimeOffset.UtcNow;
        var snapshotId = now.ToString("yyyyMMdd-HHmmss-fff");
        var snapshotRoot = Path.Combine(layoutPath, SnapshotRootFolderName);
        var snapshotDir = Path.Combine(snapshotRoot, snapshotId);
        Directory.CreateDirectory(snapshotDir);

        var captured = ImmutableArray.CreateBuilder<string>(existingTracked.Length);
        foreach (var (fileName, fullPath) in existingTracked)
        {
            var content = await File.ReadAllTextAsync(fullPath, cancellationToken).ConfigureAwait(false);
            await AtomicFileWriter.WriteAllTextAsync(
                Path.Combine(snapshotDir, fileName),
                content,
                cancellationToken: cancellationToken).ConfigureAwait(false);
            captured.Add(fileName);
        }

        PruneOldSnapshots(snapshotRoot, maxSnapshotsToKeep);

        return new ConfigSnapshotEntry(
            SnapshotId: snapshotId,
            DirectoryPath: snapshotDir,
            CreatedAtUtc: now,
            CapturedFiles: captured.ToImmutable());
    }

    /// <summary>
    /// Saves a version-tagged backup of the current layout's Catalog.json prior to an update
    /// so --clean can reliably prune obsolete packages even if Archive\GUID is absent.
    /// </summary>
    public async Task<string?> BackupCatalogForCleanAsync(
        string layoutPath,
        CancellationToken cancellationToken = default)
    {
        var activeCatalog = Path.Combine(layoutPath, "Catalog.json");
        if (!File.Exists(activeCatalog))
        {
            return null;
        }

        var version = ReadFastCatalogVersion(activeCatalog) ?? DateTimeOffset.UtcNow.ToString("yyyyMMdd_HHmmss");
        var safeVersion = SafeFileNameRegex().Replace(version, "_");
        var oldCatalogsDir = Path.Combine(layoutPath, SnapshotRootFolderName, OldCatalogsSubfolderName);
        Directory.CreateDirectory(oldCatalogsDir);

        var destPath = Path.Combine(oldCatalogsDir, $"Catalog_{safeVersion}.json");
        if (!File.Exists(destPath))
        {
            await AtomicFileWriter.WriteStreamAsync(
                destPath,
                async (dst, ct) =>
                {
                    await using var src = new FileStream(activeCatalog, FileMode.Open, FileAccess.Read, FileShare.Read);
                    await src.CopyToAsync(dst, 131072, ct).ConfigureAwait(false);
                },
                cancellationToken: cancellationToken).ConfigureAwait(false);
        }

        return destPath;
    }

    public ImmutableArray<(string CatalogPath, string Version)> ListSavedOldCatalogs(string layoutPath)
    {
        var oldCatalogsDir = Path.Combine(layoutPath, SnapshotRootFolderName, OldCatalogsSubfolderName);
        if (!Directory.Exists(oldCatalogsDir))
        {
            return ImmutableArray<(string, string)>.Empty;
        }

        var list = ImmutableArray.CreateBuilder<(string, string)>();
        foreach (var file in Directory.EnumerateFiles(oldCatalogsDir, "Catalog_*.json"))
        {
            var ver = ReadFastCatalogVersion(file) ?? Path.GetFileNameWithoutExtension(file);
            list.Add((file, ver));
        }
        return list.ToImmutable();
    }

    /// <summary>
    /// Fast header-first reader (reads first 256 KB) to extract productDisplayVersion or buildVersion
    /// from a multi-megabyte Catalog.json without loading the entire JSON DOM.
    /// </summary>
    public static string? ReadFastCatalogVersion(string catalogPath)
    {
        if (!File.Exists(catalogPath)) return null;
        try
        {
            using var reader = new StreamReader(catalogPath);
            var buffer = new char[262_144];
            var read = reader.Read(buffer, 0, buffer.Length);
            var head = new string(buffer, 0, read);

            var m1 = ProductDisplayVersionRegex().Match(head);
            if (m1.Success) return m1.Groups[1].Value;

            var m2 = BuildVersionRegex().Match(head);
            if (m2.Success) return m2.Groups[1].Value;
        }
        catch
        {
            // Ignore unreadable catalog
        }
        return null;
    }

    public ImmutableArray<ConfigSnapshotEntry> ListSnapshots(string layoutPath)
    {
        var snapshotRoot = Path.Combine(layoutPath, SnapshotRootFolderName);
        if (!Directory.Exists(snapshotRoot))
        {
            return ImmutableArray<ConfigSnapshotEntry>.Empty;
        }

        var list = ImmutableArray.CreateBuilder<ConfigSnapshotEntry>();
        foreach (var dir in Directory.EnumerateDirectories(snapshotRoot))
        {
            var name = Path.GetFileName(dir);
            if (string.Equals(name, OldCatalogsSubfolderName, StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            var files = Directory.EnumerateFiles(dir)
                .Select(Path.GetFileName)
                .Where(n => !string.IsNullOrWhiteSpace(n))
                .Cast<string>()
                .ToImmutableArray();

            list.Add(new ConfigSnapshotEntry(
                SnapshotId: name,
                DirectoryPath: dir,
                CreatedAtUtc: new DateTimeOffset(Directory.GetCreationTimeUtc(dir), TimeSpan.Zero),
                CapturedFiles: files));
        }

        return [.. list.OrderByDescending(s => s.SnapshotId, StringComparer.Ordinal)];
    }

    public async Task<int> RestoreSnapshotAsync(
        string layoutPath,
        ConfigSnapshotEntry snapshot,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(layoutPath);
        ArgumentNullException.ThrowIfNull(snapshot);

        if (!Directory.Exists(snapshot.DirectoryPath))
        {
            throw new DirectoryNotFoundException($"Snapshot directory not found: '{snapshot.DirectoryPath}'.");
        }

        var restored = 0;
        foreach (var fileName in snapshot.CapturedFiles)
        {
            var src = Path.Combine(snapshot.DirectoryPath, fileName);
            if (!File.Exists(src)) continue;

            var content = await File.ReadAllTextAsync(src, cancellationToken).ConfigureAwait(false);
            var dst = Path.Combine(layoutPath, fileName);
            await AtomicFileWriter.WriteAllTextAsync(dst, content, cancellationToken: cancellationToken)
                .ConfigureAwait(false);
            restored++;
        }

        return restored;
    }

    private static void PruneOldSnapshots(string snapshotRoot, int maxToKeep)
    {
        if (maxToKeep <= 0 || !Directory.Exists(snapshotRoot))
        {
            return;
        }

        var dirs = Directory.EnumerateDirectories(snapshotRoot)
            .Where(d => !string.Equals(Path.GetFileName(d), OldCatalogsSubfolderName, StringComparison.OrdinalIgnoreCase))
            .OrderByDescending(Path.GetFileName, StringComparer.Ordinal)
            .Skip(maxToKeep);

        foreach (var oldDir in dirs)
        {
            try { Directory.Delete(oldDir, recursive: true); } catch { /* best-effort */ }
        }
    }

    [GeneratedRegex(@"[^0-9A-Za-z\.\-_]")]
    private static partial Regex SafeFileNameRegex();

    [GeneratedRegex(@"""productDisplayVersion""\s*:\s*""([^""]+)""")]
    private static partial Regex ProductDisplayVersionRegex();

    [GeneratedRegex(@"""buildVersion""\s*:\s*""([^""]+)""")]
    private static partial Regex BuildVersionRegex();
}

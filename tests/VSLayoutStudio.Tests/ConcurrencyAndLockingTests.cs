using VSLayoutStudio.Core.Concurrency;
using VSLayoutStudio.Core.Operations;
using Xunit;

namespace VSLayoutStudio.Tests;

public sealed class ConcurrencyAndLockingTests
{
    [Fact]
    public async Task LayoutLockManager_SerializesConcurrentWritersWithoutRace()
    {
        using var lockManager = new LayoutLockManager();
        var tempLayout = Path.Combine(Path.GetTempPath(), $"vslm_lock_{Guid.NewGuid():N}");
        var activeInsideLock = 0;
        var maxConcurrentObserved = 0;

        var tasks = Enumerable.Range(0, 12).Select(async _ =>
        {
            await using var lease = await lockManager.AcquireAsync(tempLayout, TimeSpan.FromSeconds(10));
            var nowActive = Interlocked.Increment(ref activeInsideLock);
            maxConcurrentObserved = Math.Max(maxConcurrentObserved, nowActive);
            await Task.Delay(15);
            Interlocked.Decrement(ref activeInsideLock);
        });

        await Task.WhenAll(tasks);
        Assert.Equal(1, maxConcurrentObserved);
    }

    [Fact]
    public void LatestWinsCoordinator_CancelsSupersededRequestsAndTracksLatestSequence()
    {
        using var coordinator = new LatestWinsCoordinator();

        var (seq1, tok1) = coordinator.BeginNext();
        var (seq2, tok2) = coordinator.BeginNext();
        var (seq3, tok3) = coordinator.BeginNext();

        Assert.True(tok1.IsCancellationRequested);
        Assert.True(tok2.IsCancellationRequested);
        Assert.False(tok3.IsCancellationRequested);

        Assert.False(coordinator.IsLatest(seq1));
        Assert.False(coordinator.IsLatest(seq2));
        Assert.True(coordinator.IsLatest(seq3));
    }

    [Fact]
    public async Task AtomicFileWriter_HandlesConcurrentWritesWithoutCorruption()
    {
        var tempDir = Path.Combine(Path.GetTempPath(), $"vslm_atomic_{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempDir);
        var target = Path.Combine(tempDir, "settings.json");

        try
        {
            var writes = Enumerable.Range(0, 20).Select(i =>
                AtomicFileWriter.WriteAllTextAsync(target, $"{{\"iteration\": {i}}}"));
            await Task.WhenAll(writes);

            var finalContent = await File.ReadAllTextAsync(target);
            Assert.StartsWith("{\"iteration\": ", finalContent);
            Assert.EndsWith("}", finalContent);
        }
        finally
        {
            Directory.Delete(tempDir, recursive: true);
        }
    }

    [Fact]
    public async Task OrphanAuditor_IdentifiesUnreferencedFoldersAndProtectsSystemDirs()
    {
        var tempLayout = Path.Combine(Path.GetTempPath(), $"vslm_orphan_{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempLayout);

        try
        {
            // Minimal valid active Catalog.json referencing only PkgA,version=1.0.0
            var catalogJson = """
                {
                  "packages": [
                    { "id": "PkgA", "version": "1.0.0", "type": "Vsix", "payloads": [ { "size": 100 } ] }
                  ]
                }
                """;
            await File.WriteAllTextAsync(Path.Combine(tempLayout, "Catalog.json"), catalogJson);

            Directory.CreateDirectory(Path.Combine(tempLayout, "PkgA,version=1.0.0"));
            Directory.CreateDirectory(Path.Combine(tempLayout, "PkgA,version=0.9.0")); // Superseded orphan
            Directory.CreateDirectory(Path.Combine(tempLayout, "Archive"));            // Protected
            Directory.CreateDirectory(Path.Combine(tempLayout, "certificates"));       // Protected
            await File.WriteAllTextAsync(Path.Combine(tempLayout, "PkgA,version=0.9.0", "old.vsix"), "obsolete-payload");

            var auditor = new OrphanAuditorService();
            var report = await auditor.AuditAsync(tempLayout);

            Assert.Single(report.Orphans);
            Assert.Equal("PkgA,version=0.9.0", report.Orphans[0].FolderName);

            var (deleted, reclaimed, errors) = await auditor.DeleteSelectedOrphansAsync(tempLayout, report.Orphans);
            Assert.Equal(1, deleted);
            Assert.True(reclaimed > 0);
            Assert.Empty(errors);
            Assert.True(Directory.Exists(Path.Combine(tempLayout, "Archive")));
            Assert.True(Directory.Exists(Path.Combine(tempLayout, "certificates")));
            Assert.False(Directory.Exists(Path.Combine(tempLayout, "PkgA,version=0.9.0")));
        }
        finally
        {
            Directory.Delete(tempLayout, recursive: true);
        }
    }
}

using System.Collections.Concurrent;
using System.Security.Cryptography;
using System.Text;

namespace VSLayoutStudio.Core.Concurrency;

/// <summary>
/// Provides two-level race-condition-free locking for Visual Studio layout mutations:
/// 1) In-process async SemaphoreSlim(1, 1) keyed by normalized layout path.
/// 2) Cross-process named OS Mutex so two running instances of VSLayoutStudio.exe
///    cannot corrupt or contend on the same layout directory simultaneously.
/// </summary>
public sealed class LayoutLockManager : IDisposable
{
    private readonly ConcurrentDictionary<string, SemaphoreSlim> _inProcessLocks =
        new(StringComparer.OrdinalIgnoreCase);

    private int _disposed;

    public async Task<IAsyncDisposable> AcquireAsync(
        string layoutPath,
        TimeSpan? timeout = null,
        CancellationToken cancellationToken = default)
    {
        ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) != 0, this);
        ArgumentException.ThrowIfNullOrWhiteSpace(layoutPath);

        var normalizedPath = NormalizePath(layoutPath);
        var semaphore = _inProcessLocks.GetOrAdd(normalizedPath, _ => new SemaphoreSlim(1, 1));
        var effectiveTimeout = timeout ?? TimeSpan.FromSeconds(30);

        var acquiredInProcess = await semaphore.WaitAsync(effectiveTimeout, cancellationToken)
            .ConfigureAwait(false);
        if (!acquiredInProcess)
        {
            throw new TimeoutException(
                $"Another operation is already modifying layout '{normalizedPath}'. Wait for it to finish and retry.");
        }

        Mutex? crossProcessMutex = null;
        var acquiredCrossProcess = false;

        try
        {
            var mutexName = BuildMutexName(normalizedPath);
            crossProcessMutex = new Mutex(initiallyOwned: false, name: mutexName);

            // Acquire named OS mutex on a dedicated background task to avoid blocking caller thread
            // and handle AbandonedMutexException gracefully if a previous process crashed.
            acquiredCrossProcess = await Task.Run(() =>
            {
                try
                {
                    return crossProcessMutex.WaitOne(effectiveTimeout);
                }
                catch (AbandonedMutexException)
                {
                    return true;
                }
            }, cancellationToken).ConfigureAwait(false);

            if (!acquiredCrossProcess)
            {
                throw new TimeoutException(
                    $"Another running instance of VSLayout Studio currently holds the lock for '{normalizedPath}'.");
            }

            return new LayoutLockLease(semaphore, crossProcessMutex);
        }
        catch
        {
            if (acquiredCrossProcess && crossProcessMutex is not null)
            {
                try { crossProcessMutex.ReleaseMutex(); } catch { /* best-effort */ }
            }
            crossProcessMutex?.Dispose();
            semaphore.Release();
            throw;
        }
    }

    public static string NormalizePath(string path) =>
        Path.GetFullPath(path.Trim().TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar));

    public static string BuildMutexName(string normalizedPath)
    {
        var hashBytes = SHA256.HashData(Encoding.UTF8.GetBytes(normalizedPath.ToUpperInvariant()));
        var shortHash = Convert.ToHexString(hashBytes)[..16];
        return $"Local\\VSLayoutStudio_LayoutLock_{shortHash}";
    }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0)
        {
            return;
        }

        foreach (var sem in _inProcessLocks.Values)
        {
            sem.Dispose();
        }
        _inProcessLocks.Clear();
    }

    private sealed class LayoutLockLease(SemaphoreSlim semaphore, Mutex mutex) : IAsyncDisposable
    {
        private int _released;

        public ValueTask DisposeAsync()
        {
            if (Interlocked.Exchange(ref _released, 1) != 0)
            {
                return ValueTask.CompletedTask;
            }

            try
            {
                mutex.ReleaseMutex();
            }
            catch (ApplicationException)
            {
                // Released on a different thread or already released; safe fallback.
            }
            finally
            {
                mutex.Dispose();
                semaphore.Release();
            }

            return ValueTask.CompletedTask;
        }
    }
}

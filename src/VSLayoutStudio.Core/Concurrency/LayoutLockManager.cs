using System.Collections.Concurrent;
using System.Diagnostics;
using System.Security.Cryptography;
using System.Text;

namespace VSLayoutStudio.Core.Concurrency;

/// <summary>
/// Provides two-level race-condition-free locking for Visual Studio layout mutations:
/// 1) In-process async SemaphoreSlim(1, 1) keyed by normalized layout path.
/// 2) Cross-process exclusive OS lock file (FileShare.None + DeleteOnClose) so two running
///    instances of VSLayoutStudio.exe cannot contend on the same layout directory simultaneously.
///    Unlike System.Threading.Mutex, OS file locks have zero thread affinity and are safe across
///    async/await continuations while still being auto-released by the OS kernel on process crash.
/// </summary>
public sealed class LayoutLockManager : IDisposable
{
    private readonly ConcurrentDictionary<string, SemaphoreSlim> _inProcessLocks =
        new(OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal);

    private int _disposed;

    public async Task<IAsyncDisposable> AcquireAsync(
        string layoutPath,
        TimeSpan? timeout = null,
        CancellationToken cancellationToken = default)
    {
        ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) != 0, this);
        ArgumentException.ThrowIfNullOrWhiteSpace(layoutPath);

        var normalizedPath = NormalizePath(layoutPath);
        var semaphore = _inProcessLocks.GetOrAdd(normalizedPath, static _ => new SemaphoreSlim(1, 1));
        var effectiveTimeout = timeout ?? TimeSpan.FromSeconds(30);
        var sw = Stopwatch.StartNew();

        var acquiredInProcess = await semaphore.WaitAsync(effectiveTimeout, cancellationToken)
            .ConfigureAwait(false);
        if (!acquiredInProcess)
        {
            throw new TimeoutException(
                $"Another operation is already modifying layout '{normalizedPath}'. Wait for it to finish and retry.");
        }

        FileStream? lockFileStream = null;
        try
        {
            var lockFilePath = BuildLockFilePath(normalizedPath);
            var lockDir = Path.GetDirectoryName(lockFilePath);
            if (!string.IsNullOrEmpty(lockDir))
            {
                Directory.CreateDirectory(lockDir);
            }

            while (true)
            {
                cancellationToken.ThrowIfCancellationRequested();

                try
                {
                    lockFileStream = new FileStream(
                        lockFilePath,
                        FileMode.OpenOrCreate,
                        FileAccess.ReadWrite,
                        FileShare.None,
                        bufferSize: 1,
                        FileOptions.DeleteOnClose);

                    var ownerInfo = Encoding.UTF8.GetBytes($"PID={Environment.ProcessId};UTC={DateTimeOffset.UtcNow:O}");
                    lockFileStream.SetLength(0);
                    lockFileStream.Write(ownerInfo, 0, ownerInfo.Length);
                    lockFileStream.Flush();
                    break;
                }
                catch (IOException) when (sw.Elapsed < effectiveTimeout)
                {
                    await Task.Delay(50, cancellationToken).ConfigureAwait(false);
                }
                catch (UnauthorizedAccessException) when (sw.Elapsed < effectiveTimeout)
                {
                    await Task.Delay(50, cancellationToken).ConfigureAwait(false);
                }
            }

            if (lockFileStream is null)
            {
                throw new TimeoutException(
                    $"Another running instance of VSLayout Studio currently holds the lock for '{normalizedPath}'.");
            }

            return new LayoutLockLease(semaphore, lockFileStream);
        }
        catch
        {
            if (lockFileStream is not null)
            {
                try { lockFileStream.Dispose(); } catch { /* best-effort */ }
            }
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

    public static string BuildLockFilePath(string normalizedPath)
    {
        var hashBytes = SHA256.HashData(Encoding.UTF8.GetBytes(normalizedPath.ToUpperInvariant()));
        var shortHash = Convert.ToHexString(hashBytes)[..16];
        return Path.Combine(Path.GetTempPath(), "VSLayoutStudio", "Locks", $"layout_{shortHash}.lock");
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

    private sealed class LayoutLockLease(SemaphoreSlim semaphore, FileStream lockFileStream) : IAsyncDisposable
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
                lockFileStream.Dispose();
            }
            catch
            {
                // Best-effort handle release.
            }
            finally
            {
                semaphore.Release();
            }

            return ValueTask.CompletedTask;
        }
    }
}

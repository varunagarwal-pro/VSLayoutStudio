namespace VSLayoutStudio.Core.Concurrency;

/// <summary>
/// Eliminates async "stale response overwrites newer state" race conditions.
/// Each new request receives a monotonically increasing sequence token and cancels
/// any prior in-flight request before committing results.
/// </summary>
public sealed class LatestWinsCoordinator : IDisposable
{
    private readonly Lock _gate = new();
    private CancellationTokenSource? _activeCts;
    private long _currentSequence;
    private int _disposed;

    public (long Sequence, CancellationToken Token) BeginNext(CancellationToken externalToken = default)
    {
        ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) != 0, this);

        CancellationTokenSource? previousCts;
        CancellationTokenSource nextCts;
        long nextSeq;

        lock (_gate)
        {
            previousCts = _activeCts;
            nextSeq = Interlocked.Increment(ref _currentSequence);
            nextCts = externalToken.CanBeCanceled
                ? CancellationTokenSource.CreateLinkedTokenSource(externalToken)
                : new CancellationTokenSource();
            _activeCts = nextCts;
        }

        if (previousCts is not null)
        {
            try
            {
                previousCts.Cancel();
            }
            catch (ObjectDisposedException)
            {
                // Already disposed by completing work.
            }
            finally
            {
                previousCts.Dispose();
            }
        }

        return (nextSeq, nextCts.Token);
    }

    public bool IsLatest(long sequence) =>
        Volatile.Read(ref _currentSequence) == sequence;

    public void CancelActive()
    {
        CancellationTokenSource? active;
        lock (_gate)
        {
            active = _activeCts;
            _activeCts = null;
            Interlocked.Increment(ref _currentSequence);
        }

        if (active is not null)
        {
            try { active.Cancel(); } catch (ObjectDisposedException) { }
            finally { active.Dispose(); }
        }
    }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0)
        {
            return;
        }
        CancelActive();
    }
}

using System.Collections.Concurrent;
using System.Text;

namespace VSLayoutStudio.Core.Concurrency;

/// <summary>
/// Writes files atomically via a unique temporary sibling file followed by flush and
/// atomic replace, eliminating torn reads or corrupted JSON/config/binary files.
/// </summary>
public static class AtomicFileWriter
{
    private static readonly ConcurrentDictionary<string, SemaphoreSlim> PathLocks =
        new(OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal);

    private const int MaxMoveRetries = 6;
    public static async Task WriteAllTextAsync(
        string targetPath,
        string content,
        Encoding? encoding = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(targetPath);

        var directory = Path.GetDirectoryName(Path.GetFullPath(targetPath));
        if (!string.IsNullOrEmpty(directory))
        {
            Directory.CreateDirectory(directory);
        }

        var tempPath = $"{targetPath}.{Guid.NewGuid():N}.tmp";
        try
        {
            var bytes = (encoding ?? new UTF8Encoding(encoderShouldEmitUTF8Identifier: false)).GetBytes(content);
            await using (var fs = new FileStream(
                tempPath,
                FileMode.CreateNew,
                FileAccess.Write,
                FileShare.None,
                bufferSize: 65536,
                useAsync: true))
            {
                await fs.WriteAsync(bytes, cancellationToken).ConfigureAwait(false);
                await fs.FlushAsync(cancellationToken).ConfigureAwait(false);
            }

            await MoveReplaceAtomicAsync(tempPath, targetPath, cancellationToken).ConfigureAwait(false);
        }
        catch
        {
            TryDeleteQuietly(tempPath);
            throw;
        }
    }

    public static async Task WriteStreamAsync(
        string targetPath,
        Func<Stream, CancellationToken, Task> writeAction,
        Func<string, CancellationToken, Task>? postWriteValidator = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(targetPath);
        ArgumentNullException.ThrowIfNull(writeAction);

        var directory = Path.GetDirectoryName(Path.GetFullPath(targetPath));
        if (!string.IsNullOrEmpty(directory))
        {
            Directory.CreateDirectory(directory);
        }

        var tempPath = $"{targetPath}.{Guid.NewGuid():N}.tmp";
        try
        {
            await using (var fs = new FileStream(
                tempPath,
                FileMode.CreateNew,
                FileAccess.Write,
                FileShare.None,
                bufferSize: 131072,
                useAsync: true))
            {
                await writeAction(fs, cancellationToken).ConfigureAwait(false);
                await fs.FlushAsync(cancellationToken).ConfigureAwait(false);
            }

            if (postWriteValidator is not null)
            {
                await postWriteValidator(tempPath, cancellationToken).ConfigureAwait(false);
            }

            await MoveReplaceAtomicAsync(tempPath, targetPath, cancellationToken).ConfigureAwait(false);
        }
        catch
        {
            TryDeleteQuietly(tempPath);
            throw;
        }
    }

    private static async Task MoveReplaceAtomicAsync(
        string tempPath,
        string targetPath,
        CancellationToken cancellationToken)
    {
        var normalized = Path.GetFullPath(targetPath);
        var gate = PathLocks.GetOrAdd(normalized, static _ => new SemaphoreSlim(1, 1));
        await gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            for (var attempt = 0; ; attempt++)
            {
                try
                {
                    File.Move(tempPath, normalized, overwrite: true);
                    return;
                }
                catch (Exception ex) when (
                    attempt < MaxMoveRetries &&
                    (ex is UnauthorizedAccessException || ex is IOException))
                {
                    await Task.Delay(10 * (attempt + 1), cancellationToken).ConfigureAwait(false);
                }
            }
        }
        finally
        {
            gate.Release();
        }
    }

    private static void TryDeleteQuietly(string path)
    {
        try
        {
            if (File.Exists(path))
            {
                File.Delete(path);
            }
        }
        catch
        {
            // Best-effort cleanup of temp file.
        }
    }
}

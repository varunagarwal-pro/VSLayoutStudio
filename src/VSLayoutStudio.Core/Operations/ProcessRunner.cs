using System.Diagnostics;
using System.Threading.Channels;
using VSLayoutStudio.Core.Models;

namespace VSLayoutStudio.Core.Operations;

/// <summary>
/// Deadlock-free async process runner that drains StandardOutput and StandardError
/// concurrently on independent tasks into a bounded Channel while optionally tailing
/// Visual Studio's %TEMP%\dd_*.log files in parallel.
/// </summary>
public sealed class ProcessRunner
{
    public async Task<int> RunAsync(
        string fileName,
        IEnumerable<string> arguments,
        string workingDirectory,
        ChannelWriter<LogEntry>? logWriter,
        bool tailVisualStudioTempLogs = true,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(fileName);

        var startInfo = new ProcessStartInfo
        {
            FileName = fileName,
            WorkingDirectory = string.IsNullOrWhiteSpace(workingDirectory) ? Environment.CurrentDirectory : workingDirectory,
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            CreateNoWindow = true
        };

        foreach (var arg in arguments)
        {
            startInfo.ArgumentList.Add(arg);
        }

        Emit(logWriter, StudioLogLevel.Info, "Process", $"Launching: \"{fileName}\" {string.Join(' ', startInfo.ArgumentList)}");

        using var process = new Process { StartInfo = startInfo, EnableRaisingEvents = true };
        var startedAtUtc = DateTime.UtcNow;

        if (!process.Start())
        {
            throw new InvalidOperationException($"Failed to start process '{fileName}'.");
        }

        using var tailCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);

        // Concurrently drain stdout and stderr to prevent pipe buffer deadlocks.
        var stdoutTask = DrainStreamAsync(process.StandardOutput, StudioLogLevel.Bootstrapper, "stdout", logWriter, cancellationToken);
        var stderrTask = DrainStreamAsync(process.StandardError, StudioLogLevel.Warning, "stderr", logWriter, cancellationToken);
        var tailTask = tailVisualStudioTempLogs && logWriter is not null
            ? TailTempVsLogsAsync(startedAtUtc, logWriter, tailCts.Token)
            : Task.CompletedTask;

        try
        {
            await process.WaitForExitAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            TryKillTree(process);
            throw;
        }
        finally
        {
            await tailCts.CancelAsync().ConfigureAwait(false);
        }

        await Task.WhenAll(stdoutTask, stderrTask).ConfigureAwait(false);
        try { await tailTask.ConfigureAwait(false); } catch (OperationCanceledException) { }

        return process.ExitCode;
    }

    private static async Task DrainStreamAsync(
        StreamReader reader,
        StudioLogLevel level,
        string source,
        ChannelWriter<LogEntry>? writer,
        CancellationToken cancellationToken)
    {
        while (true)
        {
            var line = await reader.ReadLineAsync(cancellationToken).ConfigureAwait(false);
            if (line is null)
            {
                break;
            }

            if (!string.IsNullOrWhiteSpace(line))
            {
                var effectiveLevel = line.Contains("error", StringComparison.OrdinalIgnoreCase)
                    ? StudioLogLevel.Error
                    : level;
                Emit(writer, effectiveLevel, source, line);
            }
        }
    }

    private static async Task TailTempVsLogsAsync(
        DateTime startedAtUtc,
        ChannelWriter<LogEntry> writer,
        CancellationToken cancellationToken)
    {
        var tempDir = Path.GetTempPath();
        var fileOffsets = new Dictionary<string, long>(StringComparer.OrdinalIgnoreCase);

        while (!cancellationToken.IsCancellationRequested)
        {
            try
            {
                var logFiles = Directory.EnumerateFiles(tempDir, "dd_*.log")
                    .Where(f => File.GetLastWriteTimeUtc(f) >= startedAtUtc.AddSeconds(-5))
                    .OrderBy(File.GetLastWriteTimeUtc);

                foreach (var file in logFiles)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    fileOffsets.TryGetValue(file, out var offset);

                    await using var fs = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
                    if (fs.Length <= offset)
                    {
                        continue;
                    }

                    fs.Seek(offset, SeekOrigin.Begin);
                    using var reader = new StreamReader(fs);
                    string? line;
                    while ((line = await reader.ReadLineAsync(cancellationToken).ConfigureAwait(false)) is not null)
                    {
                        if (!string.IsNullOrWhiteSpace(line) &&
                            (line.Contains("Error", StringComparison.OrdinalIgnoreCase) ||
                             line.Contains("Warning", StringComparison.OrdinalIgnoreCase) ||
                             line.Contains("Download", StringComparison.OrdinalIgnoreCase) ||
                             line.Contains("Clean", StringComparison.OrdinalIgnoreCase) ||
                             line.Contains("Verify", StringComparison.OrdinalIgnoreCase)))
                        {
                            var lvl = line.Contains("Error", StringComparison.OrdinalIgnoreCase)
                                ? StudioLogLevel.Error
                                : StudioLogLevel.Bootstrapper;
                            Emit(writer, lvl, Path.GetFileName(file), line);
                        }
                    }

                    fileOffsets[file] = fs.Position;
                }
            }
            catch (OperationCanceledException)
            {
                break;
            }
            catch
            {
                // Transient file contention in %TEMP% is safe to ignore.
            }

            await Task.Delay(750, cancellationToken).ConfigureAwait(false);
        }
    }

    private static void Emit(ChannelWriter<LogEntry>? writer, StudioLogLevel level, string source, string message)
    {
        writer?.TryWrite(new LogEntry(DateTimeOffset.UtcNow, level, source, message));
    }

    private static void TryKillTree(Process process)
    {
        try
        {
            if (!process.HasExited)
            {
                process.Kill(entireProcessTree: true);
            }
        }
        catch
        {
            // Best-effort process cleanup.
        }
    }
}

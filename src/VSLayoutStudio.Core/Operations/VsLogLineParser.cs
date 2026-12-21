using System.Text.RegularExpressions;
using VSLayoutStudio.Core.Models;

namespace VSLayoutStudio.Core.Operations;

/// <summary>
/// Converts noisy Visual Studio setup log lines (e.g. dd_setup_20261221140427.log)
/// into concise, readable summary entries while retaining the raw text for verbose view.
/// </summary>
public static partial class VsLogLineParser
{
    /// <summary>
    /// Parses a single line from a %TEMP%\dd_*.log file. Returns null if the line
    /// should be ignored completely (blank or non-actionable boilerplate).
    /// </summary>
    public static LogEntry? ParseTempLogLine(string logFileName, string rawLine, DateTimeOffset fallbackUtc)
    {
        if (string.IsNullOrWhiteSpace(rawLine))
        {
            return null;
        }

        var trimmed = rawLine.Trim();
        var shortSource = GetShortSource(logFileName);

        var timestampUtc = fallbackUtc;
        var body = trimmed;

        var prefixMatch = VsPrefixRegex().Match(trimmed);
        if (prefixMatch.Success)
        {
            if (DateTimeOffset.TryParse(prefixMatch.Groups["ts"].Value, out var parsedTs))
            {
                // dd_*.log timestamps without offset are written in local machine time.
                timestampUtc = parsedTs.Offset == TimeSpan.Zero && !prefixMatch.Groups["ts"].Value.EndsWith('Z')
                    ? new DateTimeOffset(DateTime.SpecifyKind(parsedTs.DateTime, DateTimeKind.Local)).ToUniversalTime()
                    : parsedTs.ToUniversalTime();
            }

            body = prefixMatch.Groups["body"].Value.Trim();
        }

        if (body.Length == 0)
        {
            return null;
        }

        var isError = body.Contains("Error", StringComparison.OrdinalIgnoreCase) ||
                      body.Contains("Exception:", StringComparison.OrdinalIgnoreCase) ||
                      body.Contains("failed with", StringComparison.OrdinalIgnoreCase);
        var isWarning = !isError && body.Contains("Warning", StringComparison.OrdinalIgnoreCase);

        if (isError)
        {
            return new LogEntry(timestampUtc, StudioLogLevel.Error, shortSource, body, IsVerbose: false, RawMessage: trimmed);
        }

        if (isWarning)
        {
            return new LogEntry(timestampUtc, StudioLogLevel.Warning, shortSource, body, IsVerbose: false, RawMessage: trimmed);
        }

        // Collapse noisy BEGIN/END download pairs so Summary mode stays calm and readable.
        if (body.StartsWith("BEGIN: Downloading", StringComparison.OrdinalIgnoreCase))
        {
            return new LogEntry(timestampUtc, StudioLogLevel.Debug, shortSource, CompactDownloadMessage("Starting download", body), IsVerbose: true, RawMessage: trimmed);
        }

        if (body.StartsWith("END: Downloading", StringComparison.OrdinalIgnoreCase))
        {
            var isPackage = body.Contains("package", StringComparison.OrdinalIgnoreCase);
            var compact = CompactDownloadMessage(isPackage ? "Downloaded package" : "Downloaded", body);
            return new LogEntry(timestampUtc, StudioLogLevel.Bootstrapper, shortSource, compact, IsVerbose: false, RawMessage: trimmed);
        }

        var isActionable = body.Contains("Download", StringComparison.OrdinalIgnoreCase) ||
                           body.Contains("Clean", StringComparison.OrdinalIgnoreCase) ||
                           body.Contains("Verify", StringComparison.OrdinalIgnoreCase) ||
                           body.Contains("Repair", StringComparison.OrdinalIgnoreCase) ||
                           body.Contains("Completed", StringComparison.OrdinalIgnoreCase);

        if (!isActionable)
        {
            return null;
        }

        return new LogEntry(timestampUtc, StudioLogLevel.Bootstrapper, shortSource, CompactDownloadMessage(null, body), IsVerbose: false, RawMessage: trimmed);
    }

    public static string GetShortSource(string logFileName)
    {
        if (string.IsNullOrWhiteSpace(logFileName)) return "vs";
        var lower = logFileName.ToLowerInvariant();
        if (lower.Contains("bootstrapper")) return "bootstrap";
        if (lower.Contains("installer")) return "installer";
        if (lower.Contains("setup")) return "setup";
        if (lower.Contains("clean")) return "clean";
        if (lower.Contains("verify")) return "verify";
        return Path.GetFileNameWithoutExtension(logFileName);
    }

    private static string CompactDownloadMessage(string? verb, string body)
    {
        // Prefer quoted filename/package token when present (e.g. END: Downloading "https://.../file.vsix")
        var quoteMatch = QuotedValueRegex().Match(body);
        if (quoteMatch.Success)
        {
            var target = quoteMatch.Groups["val"].Value;
            if (Uri.TryCreate(target, UriKind.Absolute, out var uri))
            {
                var file = Path.GetFileName(uri.LocalPath);
                if (!string.IsNullOrWhiteSpace(file))
                {
                    return verb is not null ? $"{verb}: {file}" : file;
                }
            }

            if (target.Length > 100)
            {
                target = target[..97] + "...";
            }

            return verb is not null ? $"{verb}: {target}" : target;
        }

        return body;
    }

    [GeneratedRegex(@"^\[[0-9a-fA-F]+:[0-9a-fA-F]+\]\[(?<ts>[^\]]+)\]\s*(?<body>.*)$")]
    private static partial Regex VsPrefixRegex();

    [GeneratedRegex(@"""(?<val>[^""]+)""")]
    private static partial Regex QuotedValueRegex();
}

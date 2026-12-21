using System.Collections.Frozen;
using System.Collections.Immutable;
using System.IO.Compression;
using System.Text;
using System.Text.RegularExpressions;
using VSLayoutStudio.Core.Models;

namespace VSLayoutStudio.Core.Operations;

/// <summary>
/// Decodes official Microsoft Visual Studio Installer return codes, extracts error findings
/// from %TEMP%\dd_*.log files, and packages a 1-click Support Bundle (.zip) including
/// VSLayout Studio crash logs.
/// </summary>
public static partial class DiagnosticsService
{
    private static readonly FrozenDictionary<int, ExitCodeInfo> OfficialExitCodes =
        new Dictionary<int, ExitCodeInfo>
        {
            [0] = new(0, "Success", "Operation completed successfully.", "No action required.", true),
            [740] = new(740, "Elevation Required", "The operation requires Administrator privileges.", "Restart VSLayout Studio as Administrator (UAC) and retry.", false),
            [1001] = new(1001, "VS Installer Already Running", "Another Visual Studio Installer process is active.", "Close Visual Studio Installer or wait for it to finish, then retry.", false),
            [1003] = new(1003, "Visual Studio In Use", "An instance of Visual Studio is currently open.", "Close all running devenv.exe windows and retry.", false),
            [1602] = new(1602, "Operation Canceled", "The operation was canceled by the user.", "Re-run the pipeline when ready.", false),
            [1603] = new(1603, "Fatal Setup / Verify Error (1603)", "Visual Studio setup failed or --verify detected missing/corrupt payloads (commonly missing productarch=arm64 payloads on x64-only layouts).", "Inspect the matching %TEMP%\\dd_setup_*.log (look for 'Skipping layout with missing or corrupt payload') or run --fix if all architectures are intended.", false),
            [1618] = new(1618, "Another Installation Running", "Windows Installer (msiexec) or another setup is busy.", "Wait for background Windows Updates or MSI installs to finish.", false),
            [1641] = new(1641, "Success (Reboot Initiated)", "Operation succeeded and initiated a system reboot.", "Allow the reboot to complete.", true),
            [3010] = new(3010, "Success (Reboot Required)", "Operation completed successfully; reboot required before use.", "Reboot the machine when convenient.", true),
            [5003] = new(5003, "Bootstrapper Download Failed", "Bootstrapper failed to download or verify the installer.", "Check enterprise proxy/firewall rules, refresh vs_enterprise.exe, or run --fix.", false),
            [5004] = new(5004, "Operation Canceled", "Bootstrapper operation was canceled.", "Re-run the operation if needed.", false),
            [5005] = new(5005, "Command-Line Parse Error", "Invalid or unknown argument passed to the bootstrapper.", "Check for removed/invalid component IDs via Migration Resolver and inspect the log.", false),
            [5007] = new(5007, "Operation Blocked", "The computer does not meet system requirements or policy blocks the run.", "Verify OS version, pending reboot, and Group Policy settings.", false),
            [8001] = new(8001, "ARM Machine Check Failure", "Architecture mismatch detected on target machine.", "Select --arch all or arm64 in Workloads & Catalog.", false),
            [8002] = new(8002, "Background Download Precheck Failure", "Precheck failed before downloading payloads.", "Check disk space, permissions, and internet connectivity.", false),
            [8003] = new(8003, "Out-of-Support Component Failure", "A selected component is out of support and blocked by policy.", "Run Migration Resolver to remove or upgrade out-of-support IDs.", false),
            [8004] = new(8004, "Target Directory Failure", "Invalid, inaccessible, or >= 80-character layout directory.", "Ensure layout path is < 80 characters and writable.", false),
            [8005] = new(8005, "Source Payload Verification Failure", "One or more layout packages are missing or corrupted.", "Run Verify & Fix (--fix) with internet access to redownload corrupted files.", false),
            [8006] = new(8006, "Visual Studio Processes Running", "Running Visual Studio processes blocked the operation.", "Close Visual Studio processes and retry.", false),
            [8010] = new(8010, "Unsupported Operating System", "The OS version does not meet Visual Studio system requirements.", "Check Microsoft Visual Studio System Requirements.", false),
            [-1073720687] = new(-1073720687, "Connectivity Failure", "Network connection to Microsoft servers failed or timed out.", "Configure Enterprise Proxy settings and retry.", false),
            [-1073741510] = new(-1073741510, "Installer Terminated", "Visual Studio Installer was terminated externally or by user.", "Inspect %TEMP%\\dd_*.log and retry.", false)
        }.ToFrozenDictionary();

    public static ExitCodeInfo DecodeExitCode(int exitCode)
    {
        if (OfficialExitCodes.TryGetValue(exitCode, out var known))
        {
            return known;
        }

        return new ExitCodeInfo(
            Code: exitCode,
            Title: $"Unknown Failure ({exitCode})",
            Description: $"Visual Studio setup returned non-standard exit code {exitCode}.",
            Remediation: "Inspect the dd_bootstrapper / dd_setup diagnostics panel or export a Support Bundle (.zip).",
            IsSuccess: false);
    }

    public static async Task<ImmutableArray<LogDiagnosticFinding>> ScanRecentTempLogsAsync(
        TimeSpan? lookbackWindow = null,
        CancellationToken cancellationToken = default)
    {
        var window = lookbackWindow ?? TimeSpan.FromHours(24);
        var cutoffUtc = DateTime.UtcNow - window;
        var tempDir = Path.GetTempPath();
        var findings = ImmutableArray.CreateBuilder<LogDiagnosticFinding>();
        var seenSummaries = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        if (!Directory.Exists(tempDir))
        {
            return findings.ToImmutable();
        }

        var files = Directory.EnumerateFiles(tempDir, "dd_*.log")
            .Where(f => File.GetLastWriteTimeUtc(f) >= cutoffUtc)
            .OrderByDescending(File.GetLastWriteTimeUtc)
            .Take(20)
            .ToArray();

        foreach (var file in files)
        {
            cancellationToken.ThrowIfCancellationRequested();
            try
            {
                using var fs = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
                using var reader = new StreamReader(fs);
                var matchedInFile = 0;

                while (await reader.ReadLineAsync(cancellationToken).ConfigureAwait(false) is string line)
                {
                    if (matchedInFile >= 8) break;

                    if (line.Contains("Error 0x", StringComparison.OrdinalIgnoreCase) ||
                        line.Contains("Exception:", StringComparison.OrdinalIgnoreCase) ||
                        line.Contains("failed with", StringComparison.OrdinalIgnoreCase) ||
                        line.Contains("not found", StringComparison.OrdinalIgnoreCase) ||
                        line.Contains("invalid", StringComparison.OrdinalIgnoreCase))
                    {
                        var trimmed = RedactSensitiveText(line.Trim());
                        var summary = trimmed.Length > 140 ? trimmed[..140] + "..." : trimmed;
                        if (!seenSummaries.Add(summary))
                        {
                            continue;
                        }
                        findings.Add(new LogDiagnosticFinding(
                            LogFileName: Path.GetFileName(file),
                            Severity: line.Contains("Warning", StringComparison.OrdinalIgnoreCase) ? "Warning" : "Error",
                            Summary: summary,
                            RawSnippet: trimmed));
                        matchedInFile++;
                    }
                }
            }
            catch
            {
                // Skip locked or transient temp files.
            }
        }

        return findings.ToImmutable();
    }

    public static async Task<SupportBundleResult> CreateSupportBundleAsync(
        string layoutPath,
        string outputZipPath,
        IEnumerable<LogEntry> studioLogs,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(outputZipPath);

        var parentDir = Path.GetDirectoryName(Path.GetFullPath(outputZipPath));
        if (!string.IsNullOrEmpty(parentDir))
        {
            Directory.CreateDirectory(parentDir);
        }

        var tempZip = $"{outputZipPath}.{Guid.NewGuid():N}.tmp";
        var includedFiles = 0;

        try
        {
            using (var zip = ZipFile.Open(tempZip, ZipArchiveMode.Create))
            {
                // 1) Include VSLayout Studio session log (redacted)
                var sb = new StringBuilder();
                foreach (var entry in studioLogs)
                {
                    var safeMsg = RedactSensitiveText(entry.Message);
                    sb.AppendLine($"[{entry.TimestampUtc:yyyy-MM-dd HH:mm:ss} UTC] [{entry.Level}] [{entry.Source}] {safeMsg}");
                }

                var studioLogEntry = zip.CreateEntry("vslayout-studio-session.log", CompressionLevel.Optimal);
                await using (var writer = new StreamWriter(studioLogEntry.Open(), new UTF8Encoding(false)))
                {
                    await writer.WriteAsync(sb.ToString()).ConfigureAwait(false);
                }
                includedFiles++;

                // 2) Include recent VSLayout Studio crash logs
                var crashDir = CrashLogger.GetLogDirectory();
                if (Directory.Exists(crashDir))
                {
                    var crashFiles = Directory.EnumerateFiles(crashDir, "*.log")
                        .OrderByDescending(File.GetLastWriteTimeUtc)
                        .Take(10);

                    foreach (var crashFile in crashFiles)
                    {
                        cancellationToken.ThrowIfCancellationRequested();
                        try
                        {
                            var entry = zip.CreateEntry($"crash-logs/{Path.GetFileName(crashFile)}", CompressionLevel.Optimal);
                            await using var src = new FileStream(crashFile, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
                            await using var dst = entry.Open();
                            await src.CopyToAsync(dst, cancellationToken).ConfigureAwait(false);
                            includedFiles++;
                        }
                        catch
                        {
                            // Skip inaccessible log file.
                        }
                    }
                }

                // 3) Include layout metadata files (non-sensitive JSON configs only)
                if (!string.IsNullOrWhiteSpace(layoutPath) && Directory.Exists(layoutPath))
                {
                    string[] metaFiles = ["layout.json", "response.json", "layout.vsconfig", "ChannelManifest.json"];
                    foreach (var meta in metaFiles)
                    {
                        var full = Path.Combine(layoutPath, meta);
                        if (File.Exists(full))
                        {
                            zip.CreateEntryFromFile(full, $"layout-meta/{meta}", CompressionLevel.Optimal);
                            includedFiles++;
                        }
                    }
                }

                // 4) Include recent %TEMP%\dd_*.log files (last 24 hours, max 15 files)
                var cutoffUtc = DateTime.UtcNow.AddHours(-24);
                var tempDir = Path.GetTempPath();
                if (Directory.Exists(tempDir))
                {
                    var ddLogs = Directory.EnumerateFiles(tempDir, "dd_*.log")
                        .Where(f => File.GetLastWriteTimeUtc(f) >= cutoffUtc)
                        .OrderByDescending(File.GetLastWriteTimeUtc)
                        .Take(15);

                    foreach (var logFile in ddLogs)
                    {
                        cancellationToken.ThrowIfCancellationRequested();
                        try
                        {
                            var entry = zip.CreateEntry($"vs-temp-logs/{Path.GetFileName(logFile)}", CompressionLevel.Optimal);
                            await using var src = new FileStream(logFile, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
                            await using var dst = entry.Open();
                            await src.CopyToAsync(dst, cancellationToken).ConfigureAwait(false);
                            includedFiles++;
                        }
                        catch
                        {
                            // Skip locked file.
                        }
                    }
                }
            }

            File.Move(tempZip, outputZipPath, overwrite: true);
            var size = new FileInfo(outputZipPath).Length;
            return new SupportBundleResult(outputZipPath, includedFiles, size);
        }
        catch
        {
            try { if (File.Exists(tempZip)) File.Delete(tempZip); } catch { }
            throw;
        }
    }

    public static string RedactSensitiveText(string input)
    {
        if (string.IsNullOrEmpty(input))
        {
            return input;
        }

        var redacted = ProxyCredsRegex().Replace(input, "${scheme}<REDACTED>@");
        redacted = SecretFlagRegex().Replace(redacted, "${key}<REDACTED>");
        return redacted;
    }

    [GeneratedRegex(@"(?<scheme>https?://)[^/\s:@]+:[^/\s@]+@", RegexOptions.IgnoreCase)]
    private static partial Regex ProxyCredsRegex();

    [GeneratedRegex(@"(?<key>(?:password|passwd|pwd|token|authorization)\s*[=:]\s*)(""[^""]*""|'[^']*'|[^\s,;]+)", RegexOptions.IgnoreCase)]
    private static partial Regex SecretFlagRegex();
}

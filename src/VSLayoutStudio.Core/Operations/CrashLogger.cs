using System.Reflection;
using System.Runtime.InteropServices;
using System.Text;

namespace VSLayoutStudio.Core.Operations;

/// <summary>
/// Dependency-free, thread-safe crash logger that writes full diagnostic reports to
/// %LOCALAPPDATA%\VSLayoutStudio\Logs\ (with automatic fallback to %TEMP%\VSLayoutStudio\Logs\).
/// Safe to call from Program.Main, DispatcherUnhandledException, AppDomain.UnhandledException,
/// or background task fault handlers.
/// </summary>
public static class CrashLogger
{
    private static readonly Lock WriteGate = new();
    private const int MaxRetainedCrashLogs = 20;

    public static string GetLogDirectory()
    {
        try
        {
            var localAppData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
            if (!string.IsNullOrWhiteSpace(localAppData))
            {
                var dir = Path.Combine(localAppData, "VSLayoutStudio", "Logs");
                Directory.CreateDirectory(dir);
                return dir;
            }
        }
        catch
        {
            // Fall through to %TEMP% fallback.
        }

        var fallback = Path.Combine(Path.GetTempPath(), "VSLayoutStudio", "Logs");
        try { Directory.CreateDirectory(fallback); } catch { /* best-effort */ }
        return fallback;
    }

    public static string WriteCrashLog(
        string source,
        Exception exception,
        string[]? commandLineArgs = null,
        string? additionalContext = null)
    {
        ArgumentNullException.ThrowIfNull(exception);

        var nowUtc = DateTimeOffset.UtcNow;
        var report = BuildCrashReport(source, exception, nowUtc, commandLineArgs, additionalContext);

        lock (WriteGate)
        {
            var logDir = GetLogDirectory();
            var fileName = $"crash-{nowUtc:yyyyMMdd-HHmmss-fff}.log";
            var fullPath = Path.Combine(logDir, fileName);
            var latestPath = Path.Combine(logDir, "latest-crash.log");

            try
            {
                File.WriteAllText(fullPath, report, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
                File.WriteAllText(latestPath, report, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
                PruneOldLogs(logDir);
                return fullPath;
            }
            catch
            {
                var emergencyPath = Path.Combine(Path.GetTempPath(), $"VSLayoutStudio-{fileName}");
                try
                {
                    File.WriteAllText(emergencyPath, report, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
                    return emergencyPath;
                }
                catch
                {
                    return fullPath;
                }
            }
        }
    }

    public static string BuildCrashReport(
        string source,
        Exception exception,
        DateTimeOffset timestampUtc,
        string[]? commandLineArgs = null,
        string? additionalContext = null)
    {
        var sb = new StringBuilder(4096);
        var entryAsm = Assembly.GetEntryAssembly() ?? typeof(CrashLogger).Assembly;
        var appVersion = entryAsm.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion
            ?? entryAsm.GetName().Version?.ToString()
            ?? "0.14.2+20261221";

        sb.AppendLine("========================================================================");
        sb.AppendLine("  VSLayout Studio — Crash Diagnostic Report");
        sb.AppendLine("========================================================================");
        sb.AppendLine($"Timestamp (UTC)  : {timestampUtc:yyyy-MM-dd HH:mm:ss.fff} UTC");
        sb.AppendLine($"Timestamp (Local): {timestampUtc.ToLocalTime():yyyy-MM-dd HH:mm:ss.fff zzz}");
        sb.AppendLine($"Fault Source     : {source}");
        sb.AppendLine($"App Version      : {appVersion}");
        sb.AppendLine($"Runtime          : {RuntimeInformation.FrameworkDescription}");
        sb.AppendLine($"OS               : {RuntimeInformation.OSDescription} ({RuntimeInformation.OSArchitecture})");
        sb.AppendLine($"Process Arch     : {RuntimeInformation.ProcessArchitecture} (64-bit: {Environment.Is64BitProcess})");
        sb.AppendLine($"Elevated (Admin) : {LayoutInspector.IsProcessElevated()}");
        sb.AppendLine($"Base Directory   : {AppContext.BaseDirectory}");
        sb.AppendLine($"Working Directory: {Environment.CurrentDirectory}");
        sb.AppendLine($"Command Line Args: {(commandLineArgs is { Length: > 0 } ? string.Join(' ', commandLineArgs) : "<none>")}");
        if (!string.IsNullOrWhiteSpace(additionalContext))
        {
            sb.AppendLine($"Context          : {additionalContext}");
        }

        sb.AppendLine();
        sb.AppendLine("--- Exception Chain ----------------------------------------------------");
        AppendExceptionDetails(sb, exception, depth: 0);
        sb.AppendLine("========================================================================");
        return sb.ToString();
    }

    private static void AppendExceptionDetails(StringBuilder sb, Exception ex, int depth)
    {
        var indent = new string(' ', depth * 2);
        sb.AppendLine($"{indent}[Level {depth}] {ex.GetType().FullName}: {ex.Message}");
        sb.AppendLine($"{indent}HResult: 0x{ex.HResult:X8}");

        // Capture XamlParseException properties (LineNumber, LinePosition, BaseUri) without referencing WPF from Core.
        AppendOptionalProperty(sb, ex, "BaseUri", indent);
        AppendOptionalProperty(sb, ex, "LineNumber", indent);
        AppendOptionalProperty(sb, ex, "LinePosition", indent);
        AppendOptionalProperty(sb, ex, "FileName", indent);

        if (!string.IsNullOrWhiteSpace(ex.StackTrace))
        {
            sb.AppendLine($"{indent}StackTrace:");
            foreach (var line in ex.StackTrace.Split('\n'))
            {
                sb.AppendLine($"{indent}  {line.TrimEnd('\r')}");
            }
        }

        if (ex is AggregateException agg && agg.InnerExceptions.Count > 0)
        {
            for (var i = 0; i < agg.InnerExceptions.Count; i++)
            {
                sb.AppendLine();
                sb.AppendLine($"{indent}--- Aggregate InnerException [{i}] ---");
                AppendExceptionDetails(sb, agg.InnerExceptions[i], depth + 1);
            }
        }
        else if (ex.InnerException is not null)
        {
            sb.AppendLine();
            sb.AppendLine($"{indent}--- InnerException ---");
            AppendExceptionDetails(sb, ex.InnerException, depth + 1);
        }
    }

    private static void AppendOptionalProperty(StringBuilder sb, Exception ex, string propertyName, string indent)
    {
        try
        {
            var prop = ex.GetType().GetProperty(propertyName, BindingFlags.Public | BindingFlags.Instance);
            var val = prop?.GetValue(ex);
            if (val is not null && !string.IsNullOrWhiteSpace(val.ToString()))
            {
                sb.AppendLine($"{indent}{propertyName}: {val}");
            }
        }
        catch
        {
            // Ignore reflection errors on custom exception types.
        }
    }

    private static void PruneOldLogs(string logDir)
    {
        try
        {
            var oldFiles = Directory.EnumerateFiles(logDir, "crash-*.log")
                .OrderByDescending(File.GetLastWriteTimeUtc)
                .Skip(MaxRetainedCrashLogs);

            foreach (var f in oldFiles)
            {
                try { File.Delete(f); } catch { /* best-effort */ }
            }
        }
        catch
        {
            // Best-effort rotation.
        }
    }
}

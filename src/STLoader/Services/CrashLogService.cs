using System.IO;
using System.Text;

namespace STLoader.Services;

public sealed record CrashReportArtifact(
    string FilePath,
    string DirectoryPath,
    string SanitizedReport,
    string SummaryMessage);

/// <summary>
/// Writes sanitized standalone crash reports to crashlogs/ and appends crash summaries
/// to the daily log file without exposing personal OS usernames or tokens.
/// </summary>
public static class CrashLogService
{
    public static string GetCrashLogDirectory(ConfigService? configSvc = null)
    {
        var cfg = configSvc ?? new ConfigService();
        return cfg.ResolvePath("crashlogs");
    }

    public static CrashReportArtifact WriteCrashReport(Exception exception, string source, ConfigService? configSvc = null)
    {
        var cfg = configSvc ?? new ConfigService();
        var crashDir = GetCrashLogDirectory(cfg);
        var logDir = cfg.ResolvePath("logs");
        var timestamp = DateTime.Now;
        var fileName = $"crash-{timestamp:yyyyMMdd-HHmmss-fff}.log";
        var crashFilePath = Path.Combine(crashDir, fileName);

        var reportText = BuildSanitizedReport(exception, source, timestamp, logDir);

        try
        {
            Directory.CreateDirectory(crashDir);
            File.WriteAllText(crashFilePath, reportText, Encoding.UTF8);
        }
        catch
        {
            // Ignore crash file write failures if disk is read-only.
        }

        try
        {
            Directory.CreateDirectory(logDir);
            var dailyLog = Path.Combine(logDir, $"stloader-{timestamp:yyyyMMdd}.log");
            File.AppendAllText(dailyLog,
                $"[{timestamp:yyyy-MM-dd HH:mm:ss.fff}] [FATAL] [{source}] {FeedbackService.SanitizePaths(exception.ToString())}{Environment.NewLine}",
                Encoding.UTF8);
        }
        catch
        {
            // Ignore daily log append failures.
        }

        return new CrashReportArtifact(
            FilePath: crashFilePath,
            DirectoryPath: crashDir,
            SanitizedReport: reportText,
            SummaryMessage: exception.Message);
    }

    public static string BuildSanitizedReport(Exception exception, string source, DateTime timestamp, string? logDir = null)
    {
        var sb = new StringBuilder();
        sb.AppendLine("=== STLoader Crash Report ===");
        sb.AppendLine($"STLoader Version : v{UpdateService.GetCurrentVersionString()}");
        sb.AppendLine($"Local Time       : {timestamp:yyyy-MM-dd HH:mm:ss.fff zzz}");
        sb.AppendLine($"UTC Time         : {DateTimeOffset.UtcNow:yyyy-MM-dd HH:mm:ss.fff 'UTC'}");
        sb.AppendLine($"Crash Source     : {source}");
        sb.AppendLine($"OS               : {Environment.OSVersion}");
        sb.AppendLine($"Architecture     : {(Environment.Is64BitProcess ? "x64" : "x86")}");
        sb.AppendLine($".NET Runtime     : {Environment.Version}");
        sb.AppendLine();
        sb.AppendLine("--- Exception ---");
        sb.AppendLine(FeedbackService.SanitizePaths(exception.ToString()));

        if (!string.IsNullOrWhiteSpace(logDir) && Directory.Exists(logDir))
        {
            try
            {
                var latestLog = Directory.GetFiles(logDir, "stloader-*.log")
                    .OrderByDescending(f => f, StringComparer.OrdinalIgnoreCase)
                    .FirstOrDefault();
                if (latestLog is not null)
                {
                    var tail = File.ReadLines(latestLog).TakeLast(35);
                    sb.AppendLine();
                    sb.AppendLine("--- Recent Session Log Tail ---");
                    foreach (var line in tail)
                        sb.AppendLine(FeedbackService.SanitizePaths(line));
                }
            }
            catch
            {
                // Ignore tail read errors during crash handling.
            }
        }

        return sb.ToString();
    }
}

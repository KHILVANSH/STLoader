using System.IO;
using System.Text;

namespace STLoader.Services;

/// <summary>
/// Thread-safe plaintext timestamped file logger.
/// </summary>
public sealed class AppLogger
{
    private readonly object _sync = new();
    private readonly string _logDir;

    public AppLogger(string logDir)
    {
        _logDir = logDir;
        try
        {
            Directory.CreateDirectory(_logDir);
        }
        catch
        {
            // Ignore directory creation failure; Write() will retry/handle gracefully.
        }
    }

    public string CurrentLogFilePath =>
        Path.Combine(_logDir, $"stloader-{DateTime.Now:yyyyMMdd}.log");

    public void Info(string category, string message) => Write("INFO", category, message);
    public void Warn(string category, string message) => Write("WARN", category, message);
    public void Error(string category, string message) => Write("ERROR", category, message);

    public void Download(string url, string status, long bytes = 0) =>
        Write("DOWNLOAD", "HTTP", $"{url} | {status} | {bytes} bytes");

    public void FileWrite(string targetPath, long bytes, string? backupPath = null)
    {
        var suffix = string.IsNullOrEmpty(backupPath) ? string.Empty : $" | backup={backupPath}";
        Write("WRITE", "FS", $"{targetPath} | {bytes} bytes{suffix}");
    }

    private void Write(string level, string category, string message)
    {
        var line = $"[{DateTime.Now:yyyy-MM-dd HH:mm:ss.fff}] [{level}] [{category}] {message}";
        lock (_sync)
        {
            try
            {
                Directory.CreateDirectory(_logDir);
                File.AppendAllText(CurrentLogFilePath, line + Environment.NewLine, Encoding.UTF8);
            }
            catch
            {
                // Never crash the app due to logging I/O issues.
            }
        }
    }
}

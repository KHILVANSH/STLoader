using System.IO;

namespace STLoader.Services;

/// <summary>
/// Backs up existing target files to backups/YYYYMMDD-HHMMSS/ before overwriting.
/// </summary>
public sealed class BackupService
{
    private readonly string _backupRoot;
    private readonly AppLogger _logger;

    public BackupService(string backupRoot, AppLogger logger)
    {
        _backupRoot = backupRoot;
        _logger = logger;
    }

    public string CreateSessionDirectoryPath(DateTime? timestamp = null)
    {
        var stamp = (timestamp ?? DateTime.Now).ToString("yyyyMMdd-HHmmss");
        return Path.Combine(_backupRoot, stamp);
    }

    /// <summary>
    /// If <paramref name="targetPath"/> already exists, copies it into
    /// <paramref name="sessionBackupDir"/>/<paramref name="relativeSubFolder"/>/<filename>.
    /// Returns the backup file path, or null if nothing existed to back up.
    /// </summary>
    public string? BackupIfExists(string targetPath, string sessionBackupDir, string relativeSubFolder)
    {
        if (!File.Exists(targetPath))
            return null;

        var folder = string.IsNullOrWhiteSpace(relativeSubFolder)
            ? sessionBackupDir
            : Path.Combine(sessionBackupDir, relativeSubFolder);

        Directory.CreateDirectory(folder);

        var fileName = Path.GetFileName(targetPath);
        var backupPath = Path.Combine(folder, fileName);
        File.Copy(targetPath, backupPath, overwrite: true);
        _logger.Info("BACKUP", $"Backed up {targetPath} -> {backupPath}");
        return backupPath;
    }
}

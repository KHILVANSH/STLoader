namespace STLoader.Models;

public enum StepStatus
{
    Pending,
    Running,
    Succeeded,
    Skipped,
    Failed
}

/// <summary>
/// Progress state for one stage of the Add to Steam pipeline.
/// </summary>
public sealed class InstallStepProgress
{
    public required int StepIndex { get; init; }
    public required string Name { get; init; }
    public StepStatus Status { get; set; } = StepStatus.Pending;
    public string Detail { get; set; } = string.Empty;
}

/// <summary>
/// Final report of an Add to Steam operation.
/// </summary>
public sealed class InstallResult
{
    public bool Succeeded { get; init; }
    public int AppId { get; init; }
    public string Title { get; init; } = string.Empty;
    public string Summary { get; init; } = string.Empty;
    public string? ErrorMessage { get; init; }
    public string SourceUsed { get; init; } = string.Empty;
    public string? BackupDirectory { get; init; }
    public List<string> WrittenFiles { get; init; } = [];
    public List<string> BackedUpFiles { get; init; } = [];
    public List<string> CachedFiles { get; init; } = [];
    public string LogFilePath { get; init; } = string.Empty;
    public bool SteamRunning { get; init; }
    public bool SteamToolsLoaderDetected { get; init; }
}

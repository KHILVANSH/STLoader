namespace STLoader.Models;

public enum ArtifactKind
{
    Lua,
    Manifest,
    KeyVdf,
    Acf
}

/// <summary>
/// A validated, downloaded artifact file ready to be installed into Steam directories.
/// </summary>
public sealed class ArtifactFile
{
    public required string FileName { get; init; }
    public required ArtifactKind Kind { get; init; }
    public required byte[] Content { get; init; }
    public required string SourceUrl { get; init; }
    public required string CachedDownloadPath { get; init; }
}

/// <summary>
/// Complete bundle of artifacts fetched for a single Steam AppID.
/// </summary>
public sealed class ArtifactBundle
{
    public required int AppId { get; init; }
    public required string SourceSummary { get; init; }
    public required List<ArtifactFile> Files { get; init; }
    public bool FromLocalCache { get; init; }
}

/// <summary>
/// Result of validating a downloaded payload before writing to disk.
/// </summary>
public sealed record ValidationResult(bool IsValid, string Reason);

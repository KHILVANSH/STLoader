namespace STLoader.Models;

/// <summary>
/// Represents a recently visited, loaded, or unloaded game entry stored in cache/history.json.
/// </summary>
public sealed class HistoryEntry
{
    public int AppId { get; set; }
    public string Title { get; set; } = string.Empty;
    public DateTimeOffset VisitedAtUtc { get; set; } = DateTimeOffset.UtcNow;
    public string LastAction { get; set; } = "Viewed";
    public bool? HasLua { get; set; }
    public bool? HasManifest { get; set; }
}

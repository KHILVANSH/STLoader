using System.IO;
using System.Text.Json;
using STLoader.Models;

namespace STLoader.Services;

/// <summary>
/// Tracks recently visited, loaded, and unloaded games in cache/history.json.
/// </summary>
public sealed class HistoryService
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        PropertyNameCaseInsensitive = true
    };

    private readonly string _historyPath;
    private readonly object _sync = new();

    public HistoryService(string cacheRoot)
    {
        Directory.CreateDirectory(cacheRoot);
        _historyPath = Path.Combine(cacheRoot, "history.json");
    }

    public List<HistoryEntry> GetHistory(int maxItems = 60)
    {
        lock (_sync)
        {
            return LoadUnsafe()
                .OrderByDescending(h => h.VisitedAtUtc)
                .Take(maxItems)
                .ToList();
        }
    }

    public void Record(GameResult game, string action)
    {
        if (game.AppId <= 0 || string.IsNullOrWhiteSpace(game.Title))
            return;

        lock (_sync)
        {
            var list = LoadUnsafe();
            list.RemoveAll(h => h.AppId == game.AppId);
            list.Insert(0, new HistoryEntry
            {
                AppId = game.AppId,
                Title = game.Title,
                VisitedAtUtc = DateTimeOffset.UtcNow,
                LastAction = action,
                HasLua = game.HasLua,
                HasManifest = game.HasManifest
            });

            if (list.Count > 60)
                list = list.Take(60).ToList();

            SaveUnsafe(list);
        }
    }

    public void Clear()
    {
        lock (_sync)
        {
            SaveUnsafe([]);
        }
    }

    private List<HistoryEntry> LoadUnsafe()
    {
        if (!File.Exists(_historyPath)) return [];
        try
        {
            return JsonSerializer.Deserialize<List<HistoryEntry>>(File.ReadAllText(_historyPath), JsonOptions) ?? [];
        }
        catch
        {
            return [];
        }
    }

    private void SaveUnsafe(List<HistoryEntry> entries)
    {
        try
        {
            File.WriteAllText(_historyPath, JsonSerializer.Serialize(entries, JsonOptions));
        }
        catch
        {
            // Ignore persistence errors.
        }
    }
}
